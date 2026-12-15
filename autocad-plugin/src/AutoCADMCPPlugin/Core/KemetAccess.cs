using Kemet.DomainLock;

namespace AutoCADMCPPlugin.Core
{
    /// <summary>
    /// KEMET: the Kemet Domain Lock for the engine (Core\KemetDomainLock.cs, an unchanged copy of the master in the
    /// private Kemet-Corporations/Kemet-KeyMaker repo). Not allowed on this PC = no TCP bridge (Plugin.Initialize and
    /// MCPSTART), so AI apps cannot reach AutoCAD. Decided once per AutoCAD session; watch mode (Enforce = false)
    /// decides and logs only.
    /// </summary>
    internal static class KemetAccess
    {
        public static string PackageName => "AutoCAD MCP engine " + Plugin.Version + " (" + Plugin.Build + ")";

        public static bool ToolsEnabled
        {
            get
            {
                KemetDomainLock.Check(PackageName);
                return KemetDomainLock.ToolsEnabled;
            }
        }

        public static string LockedText => KemetDomainLock.LockedText;
    }
}
