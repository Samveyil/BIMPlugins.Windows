using System.Collections.Generic;

namespace BIMPlugins.Windows.RevitServer
{
    /// <summary>The structure of Revit Server that <see cref="RSN.WriteStructureAsync"/> wrote.</summary>
    public sealed class RevitServerStructure
    {
        internal RevitServerStructure(int serverCount, IReadOnlyList<RevitServerError> errors)
        {
            ServerCount = serverCount;
            Errors = errors;
        }

        /// <summary>The servers written: those with at least one project or model.</summary>
        public int ServerCount { get; }

        /// <summary>The servers and folders that could not be read, by version and server in the order given.</summary>
        public IReadOnlyList<RevitServerError> Errors { get; }
    }
}
