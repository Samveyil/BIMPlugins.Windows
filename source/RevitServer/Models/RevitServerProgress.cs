using System.Threading;

namespace BIMPlugins.Windows.RevitServer
{
    /// <summary>
    /// How far <see cref="RSN.WriteStructureAsync"/> has read the servers, for a progress bar: read it from any thread while it runs.
    /// While the servers give their lists of projects, the total of projects grows; once <see cref="IsListed"/>,
    /// it is final and <see cref="ProjectsRead"/> only goes forward to <see cref="ProjectsFound"/>.
    /// </summary>
    public sealed class RevitServerProgress
    {
        private int _serverCount;
        private int _serversListed;
        private int _projectsFound;
        private int _projectsRead;
        private int _modelsFound;

        /// <summary>The servers to read, of every version.</summary>
        public int ServerCount => Volatile.Read(ref _serverCount);

        /// <summary>The servers that gave their list of projects, or failed to.</summary>
        public int ServersListed => Volatile.Read(ref _serversListed);

        /// <summary>Every server gave its list of projects, or failed to: <see cref="ProjectsFound"/> is final.</summary>
        public bool IsListed => ServerCount != 0 && ServersListed == ServerCount;

        /// <summary>The projects of the servers listed so far.</summary>
        public int ProjectsFound => Volatile.Read(ref _projectsFound);

        /// <summary>The projects read to the end, with all their folders, whether or not every folder could be read.</summary>
        public int ProjectsRead => Volatile.Read(ref _projectsRead);

        /// <summary>The models found so far.</summary>
        public int ModelsFound => Volatile.Read(ref _modelsFound);

        internal void Start(int serverCount) => Volatile.Write(ref _serverCount, serverCount);

        // The projects are counted before the server counts as listed, so that the total is whole by then. An empty project is read already.
        internal void AddServer(int projectCount, int emptyProjectCount)
        {
            Interlocked.Add(ref _projectsFound, projectCount);
            Interlocked.Add(ref _projectsRead, emptyProjectCount);
            Interlocked.Increment(ref _serversListed);
        }

        internal void AddFailedServer() => Interlocked.Increment(ref _serversListed);

        internal void AddProjectRead() => Interlocked.Increment(ref _projectsRead);

        internal void AddModel() => Interlocked.Increment(ref _modelsFound);
    }
}
