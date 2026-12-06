namespace BIMPlugins.Windows.RevitServer
{
    /// <summary>A server or folder of Revit Server that could not be read.</summary>
    public sealed class RevitServerError
    {
        internal RevitServerError(string version, string server, string folder, string message)
        {
            Version = version;
            Server = server;
            Folder = folder;
            Message = message;
        }

        /// <summary>The Revit version of the server, such as <c>2023</c>.</summary>
        public string Version { get; }

        /// <summary>The server, such as <c>srv4</c>.</summary>
        public string Server { get; }

        /// <summary>The folder, such as <c>|Новая дорога 11|00_КООРД</c>; empty when the whole server could not be read.</summary>
        public string Folder { get; }

        /// <summary>Why, such as "the server did not answer".</summary>
        public string Message { get; }

        /// <summary><c>Revit 2023, srv4, |Новая дорога 11|00_КООРД: why</c>, or <c>Revit 2023, srv4: why</c> for the whole server.</summary>
        public override string ToString() =>
            Folder.Length == 0 ? $"Revit {Version}, {Server}: {Message}" : $"Revit {Version}, {Server}, {Folder}: {Message}";
    }
}
