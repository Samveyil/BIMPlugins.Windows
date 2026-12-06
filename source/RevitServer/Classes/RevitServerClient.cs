using BIMPlugins.Windows.Properties;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace BIMPlugins.Windows.RevitServer.Classes
{
    /// <summary>
    /// Reads the folders and models of Revit Server through its REST API, as the "Open" dialog of Revit does,
    /// into the elements of the structure file.
    /// </summary>
    internal sealed class RevitServerClient(RevitServerProgress progress, CancellationToken cancellation)
    {
        // A request may take long: the services of Revit Server 2019 and 2020 give the list of projects in one to two minutes.
        // The time counts from sending: a request waiting for its turn to a server is not timed. Cancelling stops it sooner.
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

        private static readonly DataContractJsonSerializer ContentsSerializer = new(typeof(Contents));

        // Requests to one service of a server (one version of Revit Server) at once: enough to read a large server quickly,
        // few enough not to load it. The versions on one computer are read each with its own requests.
        private const int RequestsPerServer = 6;

        // A request the network failed is sent once more before the folder is given up; one the server did not answer in time is not,
        // as it would only make the wait twice as long.
        private const int Attempts = 2;

        // Deeper folders are not read: a server that answered a path with another folder would otherwise be read endlessly.
        private const int MaxDepth = 20;

        // Keyed by "version|server".
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _serverTurns = new(StringComparer.OrdinalIgnoreCase);

#if NETFRAMEWORK
        // The versions read on each computer.
        private readonly ConcurrentDictionary<string, int> _serverVersions = new(StringComparer.OrdinalIgnoreCase);
#endif

        /// <summary>
        /// The server as the element of the structure file, null if it could not be read at all;
        /// and the folders that could not be read.
        /// </summary>
        public sealed class ServerResult(XElement node, List<RevitServerError> errors)
        {
            public XElement Node { get; } = node;
            public List<RevitServerError> Errors { get; } = errors;
        }

        // old: the server as the structure file had it, to keep what cannot be read again; null if it had none.
        // The server is in the structure if at least its list of projects was read.
        public Task<ServerResult> ReadServer(string version, string server, XElement old) =>
            Read(version, server, [], new XElement("server", new XAttribute("name", XmlSafe(server))), old);

        // A project or folder alone, at path on the server; old is it as the structure file has it.
        public Task<ServerResult> ReadFolder(string version, string server, List<string> path, XElement old) =>
            Read(version, server, path, new XElement(old.Name, old.Attribute("name")), old);

        // The node of the top is null when even its own list could not be read: the caller keeps it as it was.
        private async Task<ServerResult> Read(string version, string server, List<string> path, XElement node, XElement old)
        {
#if NETFRAMEWORK
            // .NET Framework keeps two connections to a computer unless told otherwise; each version on it has its own requests.
            var versions = _serverVersions.AddOrUpdate(server, 1, (_, count) => count + 1);
            ServicePointManager.FindServicePoint(new Uri($"http://{server}/")).ConnectionLimit = RequestsPerServer * versions;
#endif

            var errors = new List<RevitServerError>();
            var isRead = await AddContents(version, server, path, node, old, errors, isTop: true).ConfigureAwait(false);
            return new ServerResult(isRead ? node : null, errors);
        }

        // The folders of the top level of a server are projects. Revit Server keeps each model as "Name.rvt"; names starting with "_"
        // are left out. A folder that cannot be read is told and keeps what the file had (old), and the others are read on.
        // The folders right under the top (the server, or the folder read alone) are counted for the progress.
        // False if this folder could not be read.
        private async Task<bool> AddContents(string version, string server, List<string> path, XElement parent, XElement old,
            List<RevitServerError> errors, bool isTop = false)
        {
            Contents contents;
            try
            {
                if (path.Count > MaxDepth)
                    throw new InvalidOperationException(Resources.FoldersTooDeep);

                contents = await GetContents(version, server, path).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A cancelled reading is not an error of the folder.
                if (!cancellation.IsCancellationRequested)
                {
                    var why = ex is TaskCanceledException ? Resources.ServerNotAnswered : ex.GetBaseException().Message;
                    var folder = path.Count == 0 ? "" : "|" + string.Join("|", path);
                    lock (errors)
                        errors.Add(new RevitServerError(version, server, folder, why));
                }

                // The top itself is kept whole by the caller.
                if (isTop)
                    progress.AddFailedServer();
                else if (old != null)
                    parent.Add(old.Elements());

                return false;
            }

            // An empty folder is not asked for its contents: the server tells it has none.
            var folders = (contents.Folders ?? []).Select(f => (f.Name, IsModel: false, HasContents: f.HasContents ?? true));
            var models = (contents.Models ?? []).Select(m => (m.Name, IsModel: true, HasContents: false));

            // The elements are added in order first; the folders are filled at the same time after.
            var subfolders = new List<(XElement Folder, string Name, XElement Old)>();
            foreach (var (name, isModel, hasContents) in folders.Concat(models)
                .Where(i => !string.IsNullOrEmpty(i.Name) && !i.Name.StartsWith("_"))
                .OrderBy(i => i.Name))
            {
                if (isModel)
                {
                    parent.Add(new XElement("file", new XAttribute("name", XmlSafe(name))));
                    progress.AddModel();
                    continue;
                }

                var folder = new XElement(path.Count == 0 ? "project" : "folder", new XAttribute("name", XmlSafe(name)));
                parent.Add(folder);

                if (hasContents)
                    subfolders.Add((folder, name, FindChild(old, folder)));
            }

            if (isTop)
            {
                var folderCount = parent.Elements().Count(e => e.Name != "file");
                progress.AddServer(folderCount, folderCount - subfolders.Count);
            }

            await Task.WhenAll(subfolders.Select(async s =>
            {
                await AddContents(version, server, [.. path, s.Name], s.Folder, s.Old, errors).ConfigureAwait(false);
                if (isTop)
                    progress.AddProjectRead();
            })).ConfigureAwait(false);

            return true;
        }

        // GET http://server/RevitServerAdminRESTService2024/AdminRESTService.svc/|Folder|Subfolder/contents
        private async Task<Contents> GetContents(string version, string server, List<string> path)
        {
            var restPath = "|" + string.Join("|", path.Select(Uri.EscapeDataString));
            var url = $"http://{server}/RevitServerAdminRESTService{version}/AdminRESTService.svc/{restPath}/contents";

            var turn = _serverTurns.GetOrAdd($"{version}|{server}", _ => new SemaphoreSlim(RequestsPerServer));
            await turn.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        // The service answers only with these headers; it checks none of them and writes them to its log.
                        using var request = new HttpRequestMessage(HttpMethod.Get, url);
                        request.Headers.Add("User-Name", Environment.UserName);
                        request.Headers.Add("User-Machine-Name", Environment.MachineName);
                        request.Headers.Add("Operation-GUID", Guid.NewGuid().ToString());

                        using var response = await Http.SendAsync(request, cancellation).ConfigureAwait(false);
                        response.EnsureSuccessStatusCode();

                        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                        return (Contents)ContentsSerializer.ReadObject(stream);
                    }
                    catch (HttpRequestException) when (attempt < Attempts && !cancellation.IsCancellationRequested)
                    {
                    }
                }
            }
            finally
            {
                turn.Release();
            }
        }

        // The same project or folder in the structure file as it was.
        private static XElement FindChild(XElement old, XElement folder) =>
            old?.Elements(folder.Name).FirstOrDefault(e => (string)e.Attribute("name") == (string)folder.Attribute("name"));

        // A name without the characters XML cannot hold, so that saving the structure cannot fail on one odd name.
        private static string XmlSafe(string name) => new(name.Where(XmlConvert.IsXmlChar).ToArray());

        // The answer of /contents, of which only the names are needed; the other members are skipped.
        [DataContract]
        private sealed class Contents
        {
            [DataMember] public Item[] Folders { get; set; }
            [DataMember] public Item[] Models { get; set; }
        }

        [DataContract]
        private sealed class Item
        {
            [DataMember] public string Name { get; set; }
            [DataMember] public bool? HasContents { get; set; }
        }
    }
}
