using BIMPlugins.Windows.Properties;
using BIMPlugins.Windows.RevitServer.Classes;
using BIMPlugins.Windows.RevitServer.Services;
using BIMPlugins.Windows.RevitServer.ViewModels;
using BIMPlugins.Windows.RevitServer.Windows;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Xml;
using System.Xml.Linq;

namespace BIMPlugins.Windows.RevitServer
{
    /// <summary>
    /// Choosing projects on Revit Server, from the structure file at <see cref="StructureFilePath"/>, and writing that file
    /// from the servers. The windows refresh the file themselves, and offer it when there is none yet.
    /// </summary>
    public static class RSN
    {
        /// <summary>
        /// The structure file of Revit Server that the windows read and write; <c>%AppData%\BIMPlugins\RevitServer.xml</c> unless set.
        /// </summary>
        public static string StructureFilePath { get; set; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BIMPlugins", "RevitServer.xml");

        /// <summary>
        /// Servers to take for their Revit versions instead of those of RSN.ini, such as <c>["2024"] = ["srv4", "extrevit3"]</c>;
        /// null to take every version from RSN.ini.
        /// </summary>
        public static IReadOnlyDictionary<string, string[]> Servers { get; set; }

        // RSN.ini of each installed version of Revit Server: the servers the "Open" dialog of Revit shows.
        private static readonly string RevitServerFolder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk");

        private static readonly Regex RevitServerVersion = new(@"^Revit Server (\d{4})$");

        /// <summary>Lets the user choose projects; null when cancelled.</summary>
        /// <param name="version">The Revit version, such as "2023", to show its servers alone; null for every version.</param>
        public static IReadOnlyList<RevitServerFile> SelectFiles(string version = null) =>
            Show(new MultiFilesViewModel(version), vm => new MultiFilesWindow(vm),
                vm => (IReadOnlyList<RevitServerFile>)vm.Projects.Select(ToResult).ToList());

        /// <summary>Lets the user choose one project of a Revit version, such as "2023"; null when cancelled.</summary>
        public static RevitServerFile SelectFile(string version) =>
            Show(new OneFileViewModel(version), vm => new OneFileWindow(vm), vm => ToResult(vm.SelectedFile));

        /// <summary>
        /// The servers of each Revit version, such as "2023": those of <see cref="Servers"/>, and for the other versions those of
        /// <c>%ProgramData%\Autodesk\Revit Server &lt;version&gt;\Config\RSN.ini</c>, as the "Open" dialog of Revit shows them.
        /// </summary>
        public static IReadOnlyDictionary<string, string[]> GetServers()
        {
            var result = new Dictionary<string, string[]>();

            if (Directory.Exists(RevitServerFolder))
            {
                foreach (var folder in Directory.GetDirectories(RevitServerFolder, "Revit Server *"))
                {
                    var match = RevitServerVersion.Match(Path.GetFileName(folder));
                    var rsnIni = Path.Combine(folder, "Config", "RSN.ini");
                    if (!match.Success || !File.Exists(rsnIni))
                        continue;

                    var names = File.ReadAllLines(rsnIni)
                        .Select(l => l.Trim())
                        .Where(l => l.Length != 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();

                    if (names.Length != 0)
                        result[match.Groups[1].Value] = names;
                }
            }

            foreach (var version in Servers ?? new Dictionary<string, string[]>())
                result[version.Key] = version.Value;

            return result;
        }

        /// <summary>
        /// Reads the projects, folders and models of the servers of <see cref="GetServers"/> through the Revit Server REST API
        /// and writes them to <see cref="StructureFilePath"/>: every version, one version, one server or one folder;
        /// the rest of the file stays as it was. All the servers are read at the same time, a few requests to each.
        /// A server without a single project or model is left out; a server or folder that could not be read keeps what the file had.
        /// Call it off the Revit thread, or await it from a window.
        /// </summary>
        /// <param name="version">The Revit version, such as "2023", to read alone; null for every version.</param>
        /// <param name="server">A server of the version, such as "srv4", to read alone; null for every server of the version.</param>
        /// <param name="folder">A project or folder of the server, such as "Новая дорога 11/00_КООРД", to read alone; null for the whole server.</param>
        /// <param name="progress">How far the reading has gone, for a progress bar.</param>
        /// <param name="cancellation">Stops the reading; the file then stays as it was.</param>
        /// <exception cref="T:System.ArgumentException">A server without its version, or a folder without its server.</exception>
        /// <exception cref="T:System.InvalidOperationException">There is nothing to read; the message is for the user.</exception>
        /// <exception cref="T:System.OperationCanceledException">The reading was cancelled.</exception>
        public static async Task<RevitServerStructure> WriteStructureAsync(string version = null, string server = null, string folder = null,
            RevitServerProgress progress = null, CancellationToken cancellation = default)
        {
            if (server != null && version == null || folder != null && server == null)
                throw new ArgumentException("A server needs its version, and a folder its server.");

            progress ??= new RevitServerProgress();
            var client = new RevitServerClient(progress, cancellation);
            var old = LoadOldStructure();

            var structure = folder != null
                ? await ReadFolderAsync(client, old, version, server, folder, progress, cancellation).ConfigureAwait(false)
                : await ReadServersAsync(client, old, version, server, progress, cancellation).ConfigureAwait(false);

            Directory.CreateDirectory(Path.GetDirectoryName(StructureFilePath));
            new XDocument(structure.Root).Save(StructureFilePath);

            return structure.Result;
        }

        // The servers of every version, of one version, or one server; the versions and servers not read stay in the file as they were.
        private static async Task<(XElement Root, RevitServerStructure Result)> ReadServersAsync(RevitServerClient client, XElement old,
            string version, string server, RevitServerProgress progress, CancellationToken cancellation)
        {
            var toRead = server != null
                ? [(Version: version, Server: server, Order: 0)]
                : GetServers()
                    .Where(v => version == null || v.Key == version)
                    .OrderBy(v => v.Key)
                    .SelectMany(v => v.Value.Select((name, order) => (Version: v.Key, Server: name, Order: order)))
                    .ToList();

            if (toRead.Count == 0)
                throw new InvalidOperationException(version == null ? Resources.NoServers : string.Format(Resources.NoVersionServers, version));

            progress.Start(toRead.Count);

            var results = await Task.WhenAll(toRead.Select(s => client.ReadServer(s.Version, s.Server, FindServer(old, s.Version, s.Server))))
                .ConfigureAwait(false);

            // A part of the servers would make the windows lose the rest: the file stays as it was.
            cancellation.ThrowIfCancellationRequested();

            var read = toRead
                .Zip(results, (s, result) => (s.Version, s.Server, s.Order, result.Errors, Node: result.Node ?? FindServer(old, s.Version, s.Server)))
                .ToList();

            var root = old ?? new XElement("RevitServer");
            foreach (var versionRead in read.GroupBy(r => r.Version))
            {
                var oldVersion = root.Element("RSN" + versionRead.Key);

                // A whole version is written anew, its servers in the order given; one server takes its place among the others,
                // or comes last if the file had no such server.
                IEnumerable<XElement> servers;
                if (server == null)
                {
                    servers = versionRead.OrderBy(r => r.Order).Select(r => r.Node);
                }
                else
                {
                    var node = versionRead.First().Node;
                    List<XElement> others = oldVersion?.Elements("server").ToList() ?? [];
                    servers = others.Any(s => IsServer(s, server))
                        ? others.Select(s => IsServer(s, server) ? node : s)
                        : others.Append(node);
                }

                // A server without a single project or model is left out, and a version without servers.
                var newVersion = new XElement("RSN" + versionRead.Key, servers.Where(s => s?.HasElements == true).ToList());
                oldVersion?.Remove();
                if (newVersion.HasElements)
                    root.Add(newVersion);
            }

            root.ReplaceNodes(root.Elements().OrderBy(e => e.Name.LocalName).ToList());

            var written = read.Count(r => r.Node?.HasElements == true);
            var errors = read.SelectMany(r => r.Errors.OrderBy(e => e.Folder, StringComparer.Ordinal)).ToList();
            return (root, new RevitServerStructure(written, errors));
        }

        // One project or folder; the rest of the file stays as it was. It must be in the file already: the windows offer the ones they show.
        private static async Task<(XElement Root, RevitServerStructure Result)> ReadFolderAsync(RevitServerClient client, XElement old,
            string version, string server, string folder, RevitServerProgress progress, CancellationToken cancellation)
        {
            var path = folder.Split(['/', '|'], StringSplitOptions.RemoveEmptyEntries).ToList();
            var oldFolder = path.Aggregate(FindServer(old, version, server),
                    (parent, name) => parent?.Elements().FirstOrDefault(e => e.Name != "file" && (string)e.Attribute("name") == name));

            if (path.Count == 0 || oldFolder == null)
                throw new InvalidOperationException(string.Format(Resources.FolderNotInStructure, folder, server));

            progress.Start(1);

            var result = await client.ReadFolder(version, server, path, oldFolder).ConfigureAwait(false);

            cancellation.ThrowIfCancellationRequested();

            // A folder whose own list could not be read stays as it was.
            if (result.Node != null)
                oldFolder.ReplaceWith(result.Node);

            return (old, new RevitServerStructure(1, result.Errors.OrderBy(e => e.Folder, StringComparer.Ordinal).ToList()));
        }

        // The file as it was, to keep what is not read again; null when there is none or it cannot be read.
        private static XElement LoadOldStructure()
        {
            try
            {
                var root = XDocument.Load(StructureFilePath).Root;
                return root?.Name == "RevitServer" ? root : null;
            }
            catch (Exception e) when (e is XmlException || e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static XElement FindServer(XElement old, string version, string server) =>
            old?.Element("RSN" + version)?.Elements("server").FirstOrDefault(s => IsServer(s, server));

        private static bool IsServer(XElement element, string server) =>
            string.Equals((string)element.Attribute("name"), server, StringComparison.OrdinalIgnoreCase);

        private static RevitServerFile ToResult(FileItem item) => new(item.Name, item.FilePath, item.Version);

        private static TResult Show<TViewModel, TResult>(TViewModel vm, Func<TViewModel, Window> createWindow,
            Func<TViewModel, TResult> getResult) where TViewModel : RSNViewModel where TResult : class
        {
            var window = createWindow(vm);

            vm.CloseRequest += (s, e) => window.Close();

            // A window closed while the structure is read stops the reading.
            window.Closed += (s, e) => vm.CancelRefresh();

            window.ShowDialog();

            return vm.IsCancelled ? null : getResult(vm);
        }
    }
}
