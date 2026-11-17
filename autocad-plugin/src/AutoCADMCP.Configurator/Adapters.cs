using System.Text.Json.Nodes;

namespace AutoCADMCP.Configurator;

// Ported from NavisHelper.McpConfigurator (Program.FileAdapters.cs, Program.CliAdapters.cs,
// KemetClientAdapters.cs, ZCodeConfig.cs). See NOTICE.md.
internal static partial class Program
{
    internal interface IMcpClientAdapter
    {
        string Id { get; }
        DetectionResult Detect();
        ConfigureResult Configure(string mcpServerPath, bool dryRun, bool createMissing);
        ConfigureResult Remove(bool dryRun);
    }

    internal sealed record DetectionResult(string Status, string Detail, string? ConfigPath = null);

    internal sealed record ConfigureResult(string Status, string Detail, string? BackupPath = null);

    // ---------------------------------------------------------------------------------------
    // Apps configured through a file
    // ---------------------------------------------------------------------------------------

    internal abstract class FileAdapter : IMcpClientAdapter
    {
        protected FileAdapter(string id, string displayName, string configPath, string clientRootPath)
        {
            Id = id;
            DisplayName = displayName;
            ConfigPath = configPath;
            ClientRootPath = clientRootPath;
        }

        public string Id { get; }
        protected string DisplayName { get; }
        protected string ConfigPath { get; }
        protected string ClientRootPath { get; }
        internal string Name => DisplayName;
        internal string ReadOnlyConfigPath => ConfigPath;
        internal virtual bool ClientInstalled => Directory.Exists(ClientRootPath);

        public virtual DetectionResult Detect()
        {
            if (!Directory.Exists(ClientRootPath))
                return new DetectionResult("missing", DisplayName + " client directory was not found; it will be skipped.", ConfigPath);

            return File.Exists(ConfigPath)
                ? new DetectionResult("found", DisplayName + " config found.", ConfigPath)
                : new DetectionResult("missing", DisplayName + " config not found. It will be created when configuring.", ConfigPath);
        }

        public virtual ConfigureResult Configure(string mcpServerPath, bool dryRun, bool createMissing)
        {
            if (!Directory.Exists(ClientRootPath) && !createMissing)
                return new ConfigureResult("skipped",
                    $"{DisplayName} client directory was not found. Re-run with --create-missing to create {Path.GetDirectoryName(ConfigPath)}.");

            if (dryRun)
                return new ConfigureResult("dry-run", $"Would configure {DisplayName} at {ConfigPath}.");

            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            var backupPath = BackupIfExists(ConfigPath);
            ConfigureFile(mcpServerPath);
            return new ConfigureResult("configured", $"{DisplayName} now has MCP server '{ServerName}'.", backupPath);
        }

        public virtual ConfigureResult Remove(bool dryRun)
        {
            if (!File.Exists(ConfigPath))
                return new ConfigureResult("skipped", $"{DisplayName} config was not found.");

            if (dryRun)
                return new ConfigureResult("dry-run", $"Would remove MCP server '{ServerName}' from {DisplayName} at {ConfigPath}.");

            var backupPath = BackupIfExists(ConfigPath);
            return RemoveFileEntry()
                ? new ConfigureResult("removed", $"{DisplayName} no longer has MCP server '{ServerName}'.", backupPath)
                : new ConfigureResult("skipped", $"{DisplayName} config did not contain MCP server '{ServerName}'.", backupPath);
        }

        protected abstract void ConfigureFile(string mcpServerPath);

        protected abstract bool RemoveFileEntry();

        protected static string? BackupIfExists(string path)
        {
            if (!File.Exists(path))
                return null;

            var backupPath = path + ".bak_autocadmcp_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
            File.Copy(path, backupPath, overwrite: false);
            return backupPath;
        }
    }

    /// <summary>Claude Desktop, Cursor, Kimi Code, Windsurf, Antigravity: "mcpServers" → { command, args }.</summary>
    internal sealed class GenericMcpServersJsonAdapter : FileAdapter
    {
        public GenericMcpServersJsonAdapter(string id, string displayName, string configPath, string clientRootPath)
            : base(id, displayName, configPath, clientRootPath) { }

        protected override void ConfigureFile(string mcpServerPath)
        {
            var root = ReadJsonObject(ConfigPath);
            var server = EnsureObject(EnsureObject(root, "mcpServers"), ServerName);
            server["command"] = mcpServerPath;
            server["args"] = new JsonArray();
            WriteJson(ConfigPath, root);
        }

        protected override bool RemoveFileEntry()
        {
            var root = ReadJsonObject(ConfigPath);
            if (root["mcpServers"] is not JsonObject servers || !servers.Remove(ServerName))
                return false;
            WriteJson(ConfigPath, root);
            return true;
        }
    }

    /// <summary>opencode: "mcp" → { type: local, command: [exe], enabled }.</summary>
    internal sealed class OpenCodeJsonAdapter : FileAdapter
    {
        public OpenCodeJsonAdapter(string configPath, string clientRootPath)
            : base("opencode", "opencode", configPath, clientRootPath) { }

        protected override void ConfigureFile(string mcpServerPath)
        {
            var root = ReadJsonObject(ConfigPath);
            root["$schema"] ??= "https://opencode.ai/config.json";
            var server = EnsureObject(EnsureObject(root, "mcp"), ServerName);
            server["type"] = "local";
            server["command"] = new JsonArray(mcpServerPath);
            server["enabled"] = true;
            WriteJson(ConfigPath, root);
        }

        protected override bool RemoveFileEntry()
        {
            var root = ReadJsonObject(ConfigPath);
            if (root["mcp"] is not JsonObject mcp || !mcp.Remove(ServerName))
                return false;
            WriteJson(ConfigPath, root);
            return true;
        }
    }

    /// <summary>ZCode CLI: "mcp" → "servers" → { command, args }.</summary>
    internal sealed class ZCodeCliJsonAdapter : FileAdapter
    {
        public ZCodeCliJsonAdapter(string configPath, string clientRootPath)
            : base("zcode", "ZCode", configPath, clientRootPath) { }

        protected override void ConfigureFile(string mcpServerPath)
        {
            var root = ReadJsonObject(ConfigPath);
            var server = EnsureObject(EnsureObject(EnsureObject(root, "mcp"), "servers"), ServerName);
            server["command"] = mcpServerPath;
            server["args"] = new JsonArray();
            WriteJson(ConfigPath, root);
        }

        protected override bool RemoveFileEntry()
        {
            var root = ReadJsonObject(ConfigPath);
            if ((root["mcp"] as JsonObject)?["servers"] is not JsonObject servers || !servers.Remove(ServerName))
                return false;
            WriteJson(ConfigPath, root);
            return true;
        }
    }

    /// <summary>Codex: ~/.codex/config.toml, [mcp_servers.autocad-mcp]; edited without touching anything else.</summary>
    internal sealed class CodexTomlAdapter : FileAdapter
    {
        public CodexTomlAdapter(string configPath, string clientRootPath)
            : base("codex", "Codex", configPath, clientRootPath) { }

        protected override void ConfigureFile(string mcpServerPath)
        {
            var original = CodexTomlConfig.ReadFile(ConfigPath);
            var updated = CodexTomlConfig.Configure(original, mcpServerPath);
            if (!string.Equals(original, updated, StringComparison.Ordinal))
                WriteTextAtomic(ConfigPath, updated);
        }

        protected override bool RemoveFileEntry()
        {
            var original = CodexTomlConfig.ReadFile(ConfigPath);
            var updated = CodexTomlConfig.Remove(original);
            if (string.Equals(original, updated, StringComparison.Ordinal))
                return false;
            WriteTextAtomic(ConfigPath, updated);
            return true;
        }
    }

    /// <summary>VS Code: %APPDATA%\Code\User\mcp.json, "servers" → { type: stdio, command, args }.</summary>
    internal sealed class VsCodeServersJsonAdapter : FileAdapter
    {
        public VsCodeServersJsonAdapter(string configPath, string clientRootPath)
            : base("vscode", "VS Code", configPath, clientRootPath) { }

        protected override void ConfigureFile(string mcpServerPath)
        {
            var root = ReadJsonObject(ConfigPath);
            var server = EnsureObject(EnsureObject(root, "servers"), ServerName);
            server["type"] = "stdio";
            server["command"] = mcpServerPath;
            server["args"] = new JsonArray();
            WriteJson(ConfigPath, root);
        }

        protected override bool RemoveFileEntry()
        {
            var root = ReadJsonObject(ConfigPath);
            if (root["servers"] is not JsonObject servers || !servers.Remove(ServerName))
                return false;
            WriteJson(ConfigPath, root);
            return true;
        }
    }

    /// <summary>
    /// Gemini CLI: ~/.gemini/settings.json, "mcpServers". ~/.gemini is shared with Antigravity, so
    /// Gemini CLI counts as installed only when its settings file exists.
    /// </summary>
    internal sealed class GeminiCliJsonAdapter : FileAdapter
    {
        public GeminiCliJsonAdapter(string configPath, string clientRootPath)
            : base("gemini-cli", "Gemini CLI", configPath, clientRootPath) { }

        internal override bool ClientInstalled => File.Exists(ConfigPath);

        protected override void ConfigureFile(string mcpServerPath)
        {
            var root = ReadJsonObject(ConfigPath);
            var server = EnsureObject(EnsureObject(root, "mcpServers"), ServerName);
            server["command"] = mcpServerPath;
            server["args"] = new JsonArray();
            WriteJson(ConfigPath, root);
        }

        protected override bool RemoveFileEntry()
        {
            var root = ReadJsonObject(ConfigPath);
            if (root["mcpServers"] is not JsonObject servers || !servers.Remove(ServerName))
                return false;
            WriteJson(ConfigPath, root);
            return true;
        }
    }

    /// <summary>
    /// Antigravity 2.x uses ~/.gemini/config/mcp_config.json; the first release used
    /// ~/.gemini/antigravity/mcp_config.json, which is used only when the 2.x folder is absent.
    /// </summary>
    private static IMcpClientAdapter AntigravityAdapter(string userProfile)
    {
        var v2 = Path.Combine(userProfile, ".gemini", "config");
        var v1 = Path.Combine(userProfile, ".gemini", "antigravity");
        var root = Directory.Exists(v2) || !Directory.Exists(v1) ? v2 : v1;
        return new GenericMcpServersJsonAdapter("antigravity", "Antigravity", Path.Combine(root, "mcp_config.json"), root);
    }

    internal const string ClaudeDesktopConfigName = "claude_desktop_config.json";

    /// <summary>
    /// KEMET: every Claude Desktop settings folder on this PC, the one Claude most likely reads first.
    /// Claude Desktop keeps its config in a different folder depending on how and when it was installed:
    ///   1. Microsoft Store, new builds (Nov 2026): %LOCALAPPDATA%\Claude-Data\claude_&lt;id&gt;
    ///   2. Regular installer:                       %APPDATA%\Claude
    ///   3. Microsoft Store, older builds:           %LOCALAPPDATA%\Packages\Claude_&lt;id&gt;\LocalCache\Roaming\Claude
    /// An update to a new Store build leaves folder 3 behind. The configurator used to pick folder 3
    /// over everything, so on those PCs it wrote a file Claude no longer read while --status said
    /// "connected" (found by the Revit MCP on Nov 16, 2026; same fix as Kemet-Revit-Addons PR #40).
    /// Within 1 and within 3, the folder whose config was written last comes first. Only folders that
    /// exist are listed; none means Claude Desktop is not installed.
    /// </summary>
    internal static List<string> ClaudeDesktopDirs(string localAppData, string appData)
    {
        var dirs = new List<string>();
        void Add(string dir)
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) &&
                !dirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                dirs.Add(dir);
        }

        try
        {
            var data = Path.Combine(localAppData ?? "", "Claude-Data");
            if (Directory.Exists(data))
                foreach (var dir in Directory.GetDirectories(data, "claude_*").OrderByDescending(ClaudeDirLastUsed))
                    Add(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        if (!string.IsNullOrEmpty(appData))
            Add(Path.Combine(appData, "Claude"));

        try
        {
            var packages = Path.Combine(localAppData ?? "", "Packages");
            if (Directory.Exists(packages))
                foreach (var package in Directory.GetDirectories(packages, "Claude_*").OrderByDescending(ClaudeDirLastUsed))
                    Add(Path.Combine(package, "LocalCache", "Roaming", "Claude"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return dirs;
    }

    private static DateTime ClaudeDirLastUsed(string dir)
    {
        try
        {
            // For an old Store package the config sits deeper, under LocalCache\Roaming\Claude.
            foreach (var candidate in new[]
                     {
                         Path.Combine(dir, ClaudeDesktopConfigName),
                         Path.Combine(dir, "LocalCache", "Roaming", "Claude", ClaudeDesktopConfigName),
                     })
                if (File.Exists(candidate))
                    return File.GetLastWriteTimeUtc(candidate);
            return Directory.GetLastWriteTimeUtc(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>
    /// KEMET: Claude Desktop. State and the main write use the first folder of ClaudeDesktopDirs (the one
    /// Claude most likely reads); Connect and Disconnect also update every other folder that exists, best
    /// effort, so whichever one this Claude build reads has the entry. Only "mcpServers.autocad-mcp" is
    /// touched: the new Store file also holds Claude's own "preferences" and "coworkUserFilesPath".
    /// </summary>
    internal sealed class ClaudeDesktopJsonAdapter : FileAdapter
    {
        private readonly IReadOnlyList<string> _dirs;

        public ClaudeDesktopJsonAdapter(IReadOnlyList<string> dirs, string appData)
            : base("claude-desktop", "Claude Desktop",
                Path.Combine(dirs.Count > 0 ? dirs[0] : Path.Combine(appData, "Claude"), ClaudeDesktopConfigName),
                dirs.Count > 0 ? dirs[0] : Path.Combine(appData, "Claude"))
        {
            _dirs = dirs;
        }

        internal override bool ClientInstalled => _dirs.Count > 0;

        protected override void ConfigureFile(string mcpServerPath) => AddEntry(ConfigPath, mcpServerPath);

        protected override bool RemoveFileEntry() => RemoveEntry(ConfigPath);

        private static void AddEntry(string config, string mcpServerPath)
        {
            var root = ReadJsonObject(config);
            var server = EnsureObject(EnsureObject(root, "mcpServers"), ServerName);
            server["command"] = mcpServerPath;
            server["args"] = new JsonArray();
            WriteJson(config, root);
        }

        private static bool RemoveEntry(string config)
        {
            var root = ReadJsonObject(config);
            if (root["mcpServers"] is not JsonObject servers || !servers.Remove(ServerName))
                return false;
            WriteJson(config, root);
            return true;
        }

        private IEnumerable<string> ExtraConfigs =>
            _dirs.Skip(1).Select(dir => Path.Combine(dir, ClaudeDesktopConfigName));

        public override ConfigureResult Configure(string mcpServerPath, bool dryRun, bool createMissing)
        {
            var main = base.Configure(mcpServerPath, dryRun, createMissing);
            if (main.Status != "configured")
                return main;

            Verify(ConfigPath, expectEntry: true);
            var also = new List<string>();
            foreach (var config in ExtraConfigs)
            {
                try
                {
                    BackupIfExists(config);
                    AddEntry(config, mcpServerPath);
                    Verify(config, expectEntry: true);
                    also.Add(config);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"warning: could not also update {config}: {ex.Message}");
                }
            }
            return main with { Detail = main.Detail + AlsoText(also) + RestartText };
        }

        public override ConfigureResult Remove(bool dryRun)
        {
            var main = base.Remove(dryRun);
            if (dryRun)
                return main;

            if (main.Status == "removed")
                Verify(ConfigPath, expectEntry: false);
            var also = new List<string>();
            foreach (var config in ExtraConfigs.Where(File.Exists))
            {
                try
                {
                    var root = ReadJsonObject(config);
                    if (root["mcpServers"] is not JsonObject servers || !servers.ContainsKey(ServerName))
                        continue;
                    BackupIfExists(config);
                    RemoveEntry(config);
                    Verify(config, expectEntry: false);
                    also.Add(config);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"warning: could not also update {config}: {ex.Message}");
                }
            }

            // An entry left only in an older folder still counts: Disconnect must clear it.
            if (main.Status != "removed" && also.Count > 0)
                return new ConfigureResult("removed",
                    $"{DisplayName} no longer has MCP server '{ServerName}'." + AlsoText(also) + RestartText, main.BackupPath);
            return main.Status == "removed" ? main with { Detail = main.Detail + AlsoText(also) + RestartText } : main;
        }

        private const string RestartText =
            " Quit Claude Desktop from the tray icon (closing the window is not enough), then open a new chat.";

        private static string AlsoText(List<string> configs) =>
            configs.Count == 0 ? "" : " Also updated: " + string.Join(", ", configs) + ".";

        /// <summary>Re-reads the file: it must parse, and hold (or not hold) our entry.</summary>
        private static void Verify(string config, bool expectEntry)
        {
            var root = ReadJsonObject(config);
            var has = root["mcpServers"] is JsonObject servers && servers.ContainsKey(ServerName);
            if (has != expectEntry)
                throw new InvalidDataException($"{config} was written but does not read back as expected.");
        }
    }

    // ---------------------------------------------------------------------------------------
    // Apps configured through their own CLI
    // ---------------------------------------------------------------------------------------

    internal abstract class CliAdapter : IMcpClientAdapter
    {
        protected CliAdapter(string id, string displayName, string executable)
        {
            Id = id;
            DisplayName = displayName;
            Executable = executable;
        }

        public string Id { get; }
        protected string DisplayName { get; }
        protected string Executable { get; }
        internal string Name => DisplayName;
        internal string? ExecutablePath => FindExecutable(Executable);

        public DetectionResult Detect()
        {
            var command = FindExecutable(Executable);
            return command == null
                ? new DetectionResult("missing", DisplayName + " CLI was not found in PATH.")
                : new DetectionResult("found", DisplayName + " CLI found: " + command);
        }

        public ConfigureResult Configure(string mcpServerPath, bool dryRun, bool createMissing)
        {
            var command = FindExecutable(Executable);
            if (command == null)
                return new ConfigureResult("skipped", DisplayName + " CLI was not found.");

            var removeArgs = BuildRemoveArguments().ToList();
            var addArgs = BuildAddArguments(mcpServerPath).ToList();
            if (dryRun)
                return new ConfigureResult("dry-run",
                    $"Would run: {command} {string.Join(" ", removeArgs.Select(QuoteForDisplay))}; then {command} {string.Join(" ", addArgs.Select(QuoteForDisplay))}");

            var removeResult = RunProcess(command, removeArgs);
            if (removeResult.ExitCode == -1)
                return new ConfigureResult("failed", DisplayName + " CLI remove timed out: " + removeResult.Output);

            var result = RunProcess(command, addArgs);
            return result.ExitCode == 0
                ? new ConfigureResult("configured", DisplayName + " accepted MCP server '" + ServerName + "'.")
                : new ConfigureResult("failed", DisplayName + " CLI failed: " + result.Output);
        }

        public ConfigureResult Remove(bool dryRun)
        {
            var command = FindExecutable(Executable);
            if (command == null)
                return new ConfigureResult("skipped", DisplayName + " CLI was not found.");

            var removeArgs = BuildRemoveArguments().ToList();
            if (dryRun)
                return new ConfigureResult("dry-run", $"Would run: {command} {string.Join(" ", removeArgs.Select(QuoteForDisplay))}");

            var result = RunProcess(command, removeArgs);
            if (result.ExitCode == -1)
                return new ConfigureResult("failed", DisplayName + " CLI remove timed out: " + result.Output);

            return result.ExitCode == 0
                ? new ConfigureResult("removed", DisplayName + " removed MCP server '" + ServerName + "'.")
                : new ConfigureResult("skipped", DisplayName + " CLI did not remove MCP server '" + ServerName + "': " + result.Output);
        }

        protected abstract IEnumerable<string> BuildRemoveArguments();

        protected abstract IEnumerable<string> BuildAddArguments(string mcpServerPath);
    }

    /// <summary>Claude Code: `claude mcp add --scope user autocad-mcp -- &lt;exe&gt;`.</summary>
    internal sealed class ClaudeCodeCliAdapter : CliAdapter
    {
        public ClaudeCodeCliAdapter() : base("claude-code", "Claude Code", "claude") { }

        protected override IEnumerable<string> BuildAddArguments(string mcpServerPath)
        {
            yield return "mcp";
            yield return "add";
            yield return "--scope";
            yield return "user";
            yield return ServerName;
            yield return "--";
            yield return mcpServerPath;
        }

        protected override IEnumerable<string> BuildRemoveArguments()
        {
            yield return "mcp";
            yield return "remove";
            yield return "--scope";
            yield return "user";
            yield return ServerName;
        }
    }
}
