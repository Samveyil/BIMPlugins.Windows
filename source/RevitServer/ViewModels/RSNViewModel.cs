using BIMPlugins.Windows.Mvvm;
using BIMPlugins.Windows.Properties;
using BIMPlugins.Windows.RevitServer.Classes;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;

namespace BIMPlugins.Windows.RevitServer.ViewModels
{
    internal class RSNViewModel : ObservableBase
    {
        private string _filter;
        private ICollectionView _serverItems;
        private string _structureMessage;
        private bool _isReading;
        private string _progressText;
        private int _progressValue;
        private int _progressMaximum = 1;
        private bool _isProgressIndeterminate;

        private readonly string _xmlFilePath = RSN.StructureFilePath;

        // The Revit version whose servers are shown alone; null for every version.
        private readonly string _revitVersion;

        // Set while the structure is read from the servers.
        private CancellationTokenSource _refreshing;

        // A folder alone is being read: its progress counts folders, not projects.
        private bool _isReadingFolder;

        public bool IsCancelled { get; set; } = true;

        private Regex _filterRegex;

        public string Filter
        {
            get => _filter;
            set
            {
                if (SetProperty(ref _filter, value))
                    OnFilterChanged(value);
            }
        }

        public ICollectionView ServerItems
        {
            get => _serverItems;
            set => SetProperty(ref _serverItems, value);
        }

        /// <summary>Why there are no servers to show, such as a missing structure file; null when the structure is shown.</summary>
        public string StructureMessage
        {
            get => _structureMessage;
            private set => SetProperty(ref _structureMessage, value);
        }

        public bool IsReading
        {
            get => _isReading;
            private set
            {
                if (SetProperty(ref _isReading, value))
                    OnPropertyChanged(nameof(IsIdle));
            }
        }

        public bool IsIdle => !IsReading;

        public string ProgressText
        {
            get => _progressText;
            private set => SetProperty(ref _progressText, value);
        }

        public int ProgressValue
        {
            get => _progressValue;
            private set => SetProperty(ref _progressValue, value);
        }

        public int ProgressMaximum
        {
            get => _progressMaximum;
            private set => SetProperty(ref _progressMaximum, value);
        }

        public bool IsProgressIndeterminate
        {
            get => _isProgressIndeterminate;
            private set => SetProperty(ref _isProgressIndeterminate, value);
        }

        private ICommand _filterKeyDownCommand;
        private ICommand _resetAllExpandedCommand;
        private ICommand _refreshCommand;
        private ICommand _refreshItemCommand;

        public ICommand FilterKeyDownCommand => _filterKeyDownCommand ??= new RelayCommand(FilterKeyDown);
        public ICommand ResetAllExpandedCommand => _resetAllExpandedCommand ??= new RelayCommand<ICollectionView>(ResetAllExpanded);

        /// <summary>Reads the structure of the window from the servers, or stops the reading while it goes.</summary>
        public ICommand RefreshCommand => _refreshCommand ??= new RelayCommand(() =>
        {
            if (_refreshing != null)
                _refreshing.Cancel();
            else
                Refresh(_revitVersion, null, null);
        });

        /// <summary>Reads one version, server, project or folder of the tree from the servers.</summary>
        public ICommand RefreshItemCommand => _refreshItemCommand ??= new RelayCommand<FolderItem>(RefreshItem);

        private void OnFilterChanged(string value)
        {
            _filterRegex = CreateFilterRegex(value);

            if (string.IsNullOrEmpty(value))
            {
                ResetAllExpanded(ServerItems);

                RefreshAllFilters(ServerItems);
            }
        }

        private void FilterKeyDown()
        {
            ResetAllExpanded(ServerItems);

            RefreshAllFilters(ServerItems);

            if (!string.IsNullOrEmpty(Filter))
                SetExpandedForFilteredItems(ServerItems);
        }

        private void ResetAllExpanded(ICollectionView view)
        {
            if (view == null) return;

            foreach (var item in view.OfType<FolderItem>())
            {
                item.IsExpanded = false;
                if (item.Items is ICollectionView childView)
                {
                    ResetAllExpanded(childView);
                }
            }
        }
        
        private void SetExpandedForFilteredItems(ICollectionView view)
        {
            if (view == null) return;

            foreach (var item in view.OfType<FileItem>())
            {
                if (IsDirectMatch(item))
                    SetExpandedForParents(item);

                if (item is FolderItem folder && folder.Items is ICollectionView childView)
                {
                    SetExpandedForFilteredItems(childView);
                }
            }
        }
        private bool IsDirectMatch(FileItem fileItem)
        {
            if (string.IsNullOrEmpty(Filter))
                return false;

            if (MatchesFilter(fileItem.Name))
                return true;

            if (fileItem is FolderItem folderItem)
                return HasDirectMatchingChildren(folderItem);

            return false;
        }
        private bool HasDirectMatchingChildren(FolderItem folderItem)
        {
            if (folderItem.Items?.SourceCollection == null)
                return false;

            foreach (FileItem child in folderItem.Items.SourceCollection)
            {
                if (MatchesFilter(child.Name))
                    return true;

                if (child is FolderItem childFolder && HasDirectMatchingChildren(childFolder))
                    return true;
            }

            return false;
        }
        private void SetExpandedForParents(FileItem fileItem)
        {
            var parent = fileItem.Parent;
            while (parent != null && parent is FolderItem folderParent)
            {
                folderParent.IsExpanded = true;
                parent = folderParent.Parent;
            }
        }
        private void RefreshAllFilters(ICollectionView view)
        {
            if (view == null) return;

            view.Refresh();

            foreach (var item in view.OfType<FolderItem>())
            {
                if (item.Items is ICollectionView childView)
                {
                    RefreshAllFilters(childView);
                }
            }
        }

        /// <param name="revitVersion">The Revit version, such as "2023", to show its servers alone; null for every version.</param>
        public RSNViewModel(string revitVersion)
        {
            _revitVersion = revitVersion;
            Load();
        }

        /// <summary>The structure was shown again, from the file as it is now.</summary>
        protected virtual void OnStructureLoaded()
        {
        }

        // A missing or broken file, or one without the version, leaves the tree empty with the reason and the way to refresh it.
        private void Load()
        {
            try
            {
                ServerItems = _revitVersion == null ? LoadAllVersions() : LoadVersion();
                StructureMessage = null;
            }
            catch (InvalidDataException e)
            {
                ServerItems = CreateView(new List<FolderItem>());
                StructureMessage = e.Message + Environment.NewLine + Environment.NewLine + Resources.RefreshHint;
            }

            if (!string.IsNullOrEmpty(Filter))
                FilterKeyDown();

            OnStructureLoaded();
        }

        private ICollectionView LoadAllVersions()
        {
            var xRoot = LoadStructure().Element("RevitServer")
                ?? throw new InvalidDataException(string.Format(Resources.StructureFileInvalid, _xmlFilePath));

            var revits = new List<FolderItem>();
            foreach (var xRSN in xRoot.Elements())
            {
                var revitItem = new FolderItem(xRSN.Name.LocalName) { IsServer = true };

                revitItem.Items = CreateView(GetServers(xRSN, revitItem));
                revits.Add(revitItem);
            }

            return CreateView(revits);
        }

        private ICollectionView LoadVersion()
        {
            var xRSN = LoadStructure().Descendants($"RSN{_revitVersion}").FirstOrDefault()
                ?? throw new InvalidDataException(string.Format(Resources.StructureVersionNotFound, _revitVersion, _xmlFilePath));

            return CreateView(GetServers(xRSN, null));
        }

        // The item names its folders up to its server; in a window of every version the top items are the versions,
        // such as "RSN2023", with their servers under them.
        private void RefreshItem(FolderItem item)
        {
            if (item == null || _refreshing != null)
                return;

            var folders = new List<string>();
            var node = item;
            while (node != null && !node.IsServer)
            {
                folders.Insert(0, node.Name);
                node = node.Parent;
            }

            if (node == null)
                return;

            var isVersion = _revitVersion == null && node.Parent == null;
            var version = isVersion ? node.Name.Substring("RSN".Length) : node.Parent?.Name.Substring("RSN".Length) ?? _revitVersion;

            Refresh(version, isVersion ? null : node.Name, folders.Count == 0 ? null : string.Join("/", folders));
        }

        // The servers are read in the background while the window stays open; the tree is shown again from the new file,
        // with the same folders open.
        private async void Refresh(string version, string server, string folder)
        {
            var progress = new RevitServerProgress();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (s, e) => ShowProgress(progress);

            using var cancellation = new CancellationTokenSource();
            _refreshing = cancellation;
            _isReadingFolder = folder != null;
            IsReading = true;
            ShowProgress(progress);
            timer.Start();

            try
            {
                var structure = await RSN.WriteStructureAsync(version, server, folder, progress, cancellation.Token);

                var expanded = new HashSet<string>();
                GetExpanded(ServerItems?.SourceCollection, "", expanded);

                Load();

                SetExpanded(ServerItems?.SourceCollection, "", expanded);

                if (structure.Errors.Count != 0)
                    ReportDialog.Show(structure.Errors.Select(e => e.ToString())
                        .Prepend(string.Format(Resources.StructureRefreshedWithErrors, structure.ServerCount)), Resources.RefreshTitle);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                MessageDialog.Show(string.Format(Resources.StructureNotRefreshed, e.Message), Resources.RefreshTitle, icon: MessageIcon.Warning);
            }
            finally
            {
                timer.Stop();
                _refreshing = null;
                IsReading = false;
            }
        }

        // The open folders by their names from the top, such as "/RSN2023/srv4/Project".
        private static void GetExpanded(IEnumerable items, string path, HashSet<string> expanded)
        {
            foreach (var folder in items?.OfType<FolderItem>() ?? [])
            {
                var folderPath = path + "/" + folder.Name;
                if (folder.IsExpanded)
                    expanded.Add(folderPath);

                GetExpanded(folder.Items?.SourceCollection, folderPath, expanded);
            }
        }

        private static void SetExpanded(IEnumerable items, string path, HashSet<string> expanded)
        {
            foreach (var folder in items?.OfType<FolderItem>() ?? [])
            {
                var folderPath = path + "/" + folder.Name;
                if (expanded.Contains(folderPath))
                    folder.IsExpanded = true;

                SetExpanded(folder.Items?.SourceCollection, folderPath, expanded);
            }
        }

        /// <summary>Stops reading the structure, if it is being read; the file stays as it was.</summary>
        public void CancelRefresh() => _refreshing?.Cancel();

        // While the servers give their lists of projects, the total is not known and the bar runs without percent;
        // after that it only goes forward.
        private void ShowProgress(RevitServerProgress progress)
        {
            var isListed = progress.IsListed;

            IsProgressIndeterminate = !isListed;
            ProgressMaximum = Math.Max(progress.ProjectsFound, 1);
            ProgressValue = isListed ? progress.ProjectsRead : 0;
            ProgressText = (isListed, _isReadingFolder) switch
            {
                (true, true) => string.Format(Resources.ReadingFolders, progress.ProjectsRead, progress.ProjectsFound, progress.ModelsFound),
                (true, false) => string.Format(Resources.ReadingProjects, progress.ProjectsRead, progress.ProjectsFound, progress.ModelsFound),
                (false, true) => Resources.ReadingFolderList,
                (false, false) => string.Format(Resources.ReadingProjectLists, progress.ServersListed, progress.ServerCount),
            };
        }

        private List<FolderItem> GetServers(XElement xRSN, FolderItem parent)
        {
            var servers = new List<FolderItem>();
            foreach (var xServer in xRSN.Elements())
            {
                var serverItem = new FolderItem(xServer.Attribute("name").Value) { IsServer = true, Parent = parent };
                GetData(serverItem, xServer);

                servers.Add(serverItem);
            }

            return servers;
        }

        private ICollectionView CreateView<T>(List<T> items) where T : FileItem
        {
            var view = CollectionViewSource.GetDefaultView(items);
            view.Filter = UniversalFilter;
            return view;
        }

        // Every problem with the structure file comes out as InvalidDataException with a message for the user.
        private XDocument LoadStructure()
        {
            if (!File.Exists(_xmlFilePath))
                throw new InvalidDataException(string.Format(Resources.StructureFileNotFound, _xmlFilePath));

            try
            {
                return XDocument.Load(_xmlFilePath);
            }
            catch (Exception e) when (e is XmlException || e is IOException || e is UnauthorizedAccessException)
            {
                throw new InvalidDataException(string.Format(Resources.StructureFileInvalid, _xmlFilePath), e);
            }
        }

        private void GetData(FileItem item, XElement xElement)
        {
            var items = new List<FileItem>();
            foreach (var xChildElement in xElement.Elements())
            {
                if (xChildElement.Name == "project" || xChildElement.Name == "folder")
                {
                    if (xChildElement.HasElements)
                    {
                        var childItem = new FolderItem(xChildElement.Attribute("name").Value)
                        {
                            Parent = item as FolderItem,
                        };
                        items.Add(childItem);
                        GetData(childItem, xChildElement);
                    }
                }
                else if (xChildElement.Name == "file")
                {
                    var fileItem = new FileItem(xChildElement.Attribute("name").Value)
                    {
                        Parent = item as FolderItem,
                        FilePath = GetRSNPath(xChildElement),
                        Version = xChildElement.Ancestors("server").First().Parent.Name.LocalName.Replace("RSN", "")
                    };
                    items.Add(fileItem);
                }
            }

            if (item is FolderItem folderItem)
            {
                folderItem.Items = CreateView(items);
            }
        }

        private bool UniversalFilter(object item)
        {
            if (string.IsNullOrEmpty(Filter))
                return true;

            var fileItem = (FileItem)item;

            if (MatchesFilter(fileItem.Name))
                return true;

            if (AnyParentMatchesFilter(fileItem))
                return true;

            if (fileItem is FolderItem folderItem)
                return HasMatchingChildren(folderItem);

            return false;
        }
        private bool AnyParentMatchesFilter(FileItem fileItem)
        {
            var parent = fileItem.Parent;
            while (parent != null)
            {
                if (MatchesFilter(parent.Name))
                    return true;
                
                parent = parent.Parent;
            }
            return false;
        }
        private bool HasMatchingChildren(FolderItem folderItem)
        {
            if (folderItem.Items?.SourceCollection == null)
                return false;

            foreach (FileItem child in folderItem.Items.SourceCollection)
            {
                if (MatchesFilter(child.Name))
                    return true;

                if (AnyParentMatchesFilter(child))
                    return true;

                if (child is FolderItem childFolder && HasMatchingChildren(childFolder))
                    return true;
            }

            return false;
        }

        // A filter that is not a valid regular expression, such as "(" or "[", is searched for as plain text.
        private static Regex CreateFilterRegex(string filter)
        {
            if (string.IsNullOrEmpty(filter))
                return null;

            try
            {
                return new Regex(filter, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException)
            {
                return new Regex(Regex.Escape(filter), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
        }

        private bool MatchesFilter(string name) => _filterRegex != null && name != null && _filterRegex.IsMatch(name);

        private string GetRSNPath(XElement fileElement)
        {
            var pathParts = new List<string>();

            var fileName = fileElement.Attribute("name")?.Value;
            if (!string.IsNullOrEmpty(fileName))
                pathParts.Add(fileName);

            XElement current = fileElement.Parent;
            string serverName = null;

            while (current != null)
            {
                var elementName = current.Name.LocalName;
                var nameAttr = current.Attribute("name")?.Value;

                switch (elementName)
                {
                    case "folder":
                        if (!string.IsNullOrEmpty(nameAttr))
                            pathParts.Insert(0, nameAttr);
                        break;

                    case "project":
                        if (!string.IsNullOrEmpty(nameAttr))
                            pathParts.Insert(0, nameAttr);
                        break;

                    case "server":
                        serverName = nameAttr;
                        break;
                }

                current = current.Parent;
            }

            if (!string.IsNullOrEmpty(serverName) && pathParts.Count > 0)
            {
                return $"RSN://{serverName}/{string.Join("/", pathParts)}";
            }

            return string.Empty;
        }


        public event EventHandler CloseRequest;
        public void RaiseCloseRequest()
        {
            CloseRequest?.Invoke(this, EventArgs.Empty);
        }
    }
}