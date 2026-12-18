using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MCPForUnity.Editor.Clients;
using MCPForUnity.Editor.Helpers;
using MCPForUnity.Editor.Models;
using MCPForUnity.External.Tommy;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MCPForUnity.Editor.Services
{
    /// <summary>
    /// Implementation of client configuration service
    /// </summary>
    public class ClientConfigurationService : IClientConfigurationService
    {
        private readonly List<IMcpClientConfigurator> configurators;

        public ClientConfigurationService()
        {
            configurators = McpClientRegistry.All.ToList();
        }

        public IReadOnlyList<IMcpClientConfigurator> GetAllClients() => configurators;

        public void ConfigureClient(IMcpClientConfigurator configurator)
        {
            // When using a local server path, clean stale build artifacts first.
            // This prevents old deleted .py files from being picked up by Python's auto-discovery.
            if (AssetPathUtility.IsLocalServerPath())
            {
                AssetPathUtility.CleanLocalServerBuildArtifacts();
            }

            ConfigureWithTransportCoercion(configurator);
        }

        public ClientConfigurationSummary ConfigureAllDetectedClients()
        {
            // When using a local server path, clean stale build artifacts once before configuring all clients.
            if (AssetPathUtility.IsLocalServerPath())
            {
                AssetPathUtility.CleanLocalServerBuildArtifacts();
            }

            var summary = new ClientConfigurationSummary();
            foreach (var configurator in configurators)
            {
                if (!configurator.IsInstalled)
                {
                    summary.SkippedCount++;
                    continue;
                }
                try
                {
                    // Always re-run configuration so core fields stay current
                    configurator.CheckStatus(attemptAutoRewrite: false);
                    ConfigureWithTransportCoercion(configurator);
                    summary.SuccessCount++;
                    summary.Messages.Add($"✓ {configurator.DisplayName}: Configured successfully");
                }
                catch (Exception ex)
                {
                    summary.FailureCount++;
                    summary.Messages.Add($"⚠ {configurator.DisplayName}: {ex.Message}");
                }
            }

            return summary;
        }

        public ProjectAutoConfigureResult ConfigureProjectIsolatedClients(string customServerName = null)
        {
            const int startPort = 8080;
            const int endPort = 8199;

            // Ensure HTTP Local mode so per-project ports & isolated server names apply cleanly.
            EditorConfigurationCache.Instance.SetUseHttpTransport(true);
            EditorConfigurationCache.Instance.SetHttpTransportScope("local");

            string previousUrl = HttpEndpointUtility.GetLocalBaseUrl();
            int currentPort = TryExtractLocalPort(previousUrl);

            // Scan installed client configs to discover ports & server names already claimed by other projects.
            var configuredPortsByServer = CollectConfiguredLocalPortsByServerName();

            string defaultProjectName = ProjectHttpPrefs.GetDefaultProjectServerName();
            bool hasCustomName = !string.IsNullOrWhiteSpace(customServerName);
            string requestedName = hasCustomName
                ? ProjectHttpPrefs.SanitizeServerName(customServerName)
                : ProjectHttpPrefs.GetProjectServerName();

            if (string.Equals(requestedName, ProjectHttpPrefs.DefaultServerName, StringComparison.OrdinalIgnoreCase))
            {
                requestedName = defaultProjectName;
            }

            // If another project with the same folder name already claimed this default server name
            // on a different port, append a short project path hash to avoid clobbering it.
            bool isDefaultName = string.Equals(requestedName, defaultProjectName, StringComparison.OrdinalIgnoreCase);
            if (isDefaultName
                && !ProjectHttpPrefs.UseProjectServerName
                && configuredPortsByServer.TryGetValue(requestedName, out int existingNamePort)
                && existingNamePort > 0
                && existingNamePort != currentPort)
            {
                string suffix = "_" + ProjectHttpPrefs.GetShortProjectHash();
                string baseName = requestedName.Length + suffix.Length > 48
                    ? requestedName.Substring(0, 48 - suffix.Length).TrimEnd('_', '-')
                    : requestedName;
                requestedName = baseName + suffix;
            }

            var portsClaimedByOthers = new HashSet<int>();
            foreach (var kvp in configuredPortsByServer)
            {
                if (string.Equals(kvp.Key, requestedName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(kvp.Key, ProjectHttpPrefs.DefaultServerName, StringComparison.OrdinalIgnoreCase)
                    && kvp.Value == currentPort)
                    continue;
                if (kvp.Value > 0)
                    portsClaimedByOthers.Add(kvp.Value);
            }

            int chosenPort = -1;
            bool currentPortOwnedByUs = false;
            try
            {
                currentPortOwnedByUs = MCPServiceLocator.Server.HasManagedLocalHttpServerOnConfiguredPort();
            }
            catch { }

            if (currentPort >= 1024 && currentPort <= 65535
                && !portsClaimedByOthers.Contains(currentPort)
                && (currentPortOwnedByUs || PortManager.IsPortAvailable(currentPort)))
            {
                chosenPort = currentPort;
            }
            else
            {
                for (int port = startPort; port <= endPort; port++)
                {
                    if (portsClaimedByOthers.Contains(port))
                        continue;
                    if (!PortManager.IsPortAvailable(port))
                        continue;
                    chosenPort = port;
                    break;
                }
            }

            if (chosenPort < 0)
            {
                throw new InvalidOperationException($"No available local HTTP port found in range {startPort}-{endPort}.");
            }

            string newBaseUrl = $"http://127.0.0.1:{chosenPort}";
            ProjectHttpPrefs.SetProjectServerName(requestedName);
            ProjectHttpPrefs.UseProjectServerName = true;
            HttpEndpointUtility.SaveLocalBaseUrl(newBaseUrl);
            EditorConfigurationCache.Instance.SetHttpBaseUrl(HttpEndpointUtility.GetLocalBaseUrl());

            var summary = ConfigureAllDetectedClients();

            return new ProjectAutoConfigureResult
            {
                ServerName = requestedName,
                BaseUrl = HttpEndpointUtility.GetLocalBaseUrl(),
                McpRpcUrl = HttpEndpointUtility.GetLocalMcpRpcUrl(),
                PreviousUrl = previousUrl,
                PortChanged = !string.Equals(previousUrl?.TrimEnd('/'), newBaseUrl, StringComparison.OrdinalIgnoreCase),
                Summary = summary
            };
        }

        private Dictionary<string, int> CollectConfiguredLocalPortsByServerName()
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var configurator in configurators)
            {
                if (!configurator.IsInstalled)
                    continue;

                string path;
                try { path = configurator.GetConfigPath(); }
                catch { continue; }

                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    continue;

                if (configurator is JsonFileMcpConfigurator jsonCfg)
                {
                    CollectPortsFromJsonConfig(path, jsonCfg.Client, result);
                }
                else if (configurator is CodexMcpConfigurator)
                {
                    CollectPortsFromCodexConfig(path, result);
                }
            }

            return result;
        }

        private static void CollectPortsFromJsonConfig(string path, McpClient client, Dictionary<string, int> result)
        {
            try
            {
                var root = JsonConvert.DeserializeObject<JToken>(File.ReadAllText(path)) as JObject;
                if (root == null) return;

                var containers = new List<JObject>();
                if (client != null && client.IsVsCodeLayout)
                {
                    if (root["servers"] is JObject s1) containers.Add(s1);
                    if (root["mcp"]?["servers"] is JObject s2) containers.Add(s2);
                }
                else
                {
                    var c = ConfigJsonBuilder.FindContainer(root, ConfigJsonBuilder.GetContainerPath(client, false));
                    if (c != null) containers.Add(c);
                }

                foreach (var container in containers)
                {
                    foreach (var prop in container.Properties())
                    {
                        if (prop.Value is not JObject node) continue;
                        string url = node["serverUrl"]?.ToString() ?? node["url"]?.ToString();
                        int port = TryExtractLocalPort(url);
                        if (port > 0 && !result.ContainsKey(prop.Name))
                        {
                            result[prop.Name] = port;
                        }
                    }
                }
            }
            catch { }
        }

        private static void CollectPortsFromCodexConfig(string path, Dictionary<string, int> result)
        {
            try
            {
                string toml = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(toml)) return;

                using var reader = new StringReader(toml);
                var root = TOML.Parse(reader);
                TomlTable servers = null;
                if (root.TryGetNode("mcp_servers", out var n1) && n1 is TomlTable t1) servers = t1;
                else if (root.TryGetNode("mcpServers", out var n2) && n2 is TomlTable t2) servers = t2;
                if (servers == null) return;

                foreach (string key in servers.Keys)
                {
                    if (!servers.TryGetNode(key, out var node) || node is not TomlTable tbl) continue;
                    if (!tbl.TryGetNode("url", out var urlNode) || urlNode is not TomlString urlStr) continue;
                    int port = TryExtractLocalPort(urlStr.Value);
                    if (port > 0 && !result.ContainsKey(key))
                    {
                        result[key] = port;
                    }
                }
            }
            catch { }
        }

        private static int TryExtractLocalPort(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return -1;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return -1;
            if (!HttpEndpointUtility.IsLoopbackHost(uri.Host)) return -1;
            return uri.Port > 0 ? uri.Port : -1;
        }

        private static void ConfigureWithTransportCoercion(IMcpClientConfigurator configurator)
        {
            bool originalHttp = EditorConfigurationCache.Instance.UseHttpTransport;
            try
            {
                CoerceTransportFor(configurator);
                configurator.Configure();
            }
            finally
            {
                EditorConfigurationCache.Instance.SetUseHttpTransport(originalHttp);
            }
        }

        public bool CheckClientStatus(IMcpClientConfigurator configurator, bool attemptAutoRewrite = true)
        {
            var previous = configurator.Status;
            // Status checks must not move a shared client entry to the current project's local port.
            var current = configurator.CheckStatus(attemptAutoRewrite && AllowsAutomaticClientRewrite());
            return current != previous;
        }

        internal static bool AllowsAutomaticClientRewrite() =>
            HttpEndpointUtility.GetCurrentServerTransport() != ConfiguredTransport.Http;

        private static void CoerceTransportFor(IMcpClientConfigurator configurator)
        {
            var supported = configurator.SupportedTransports;
            if (supported == null || supported.Count == 0) return;

            bool currentlyHttp = EditorConfigurationCache.Instance.UseHttpTransport;
            var requested = currentlyHttp ? ConfiguredTransport.Http : ConfiguredTransport.Stdio;

            // Accept any HTTP variant (Http, HttpRemote) when the user wants HTTP — a client that
            // only supports HttpRemote should not get coerced to stdio just because Http isn't
            // explicitly listed.
            if (SupportsRequested(supported, requested)) return;

            // Fall back in the direction of the user's intent: if they wanted HTTP, prefer any
            // HTTP variant the client does support; otherwise prefer stdio. Honors the
            // configurator's declared order when more than one option remains.
            ConfiguredTransport chosen = PickFallback(supported, requested);
            bool needHttp = IsHttpVariant(chosen);
            if (EditorConfigurationCache.Instance.UseHttpTransport != needHttp)
            {
                EditorConfigurationCache.Instance.SetUseHttpTransport(needHttp);
                McpLog.Info(
                    $"[{configurator.DisplayName}] auto-selected {chosen} transport (client does not support {requested}).");
            }
        }

        private static bool IsHttpVariant(ConfiguredTransport t)
            => t == ConfiguredTransport.Http || t == ConfiguredTransport.HttpRemote;

        private static bool SupportsRequested(IReadOnlyList<ConfiguredTransport> supported, ConfiguredTransport requested)
        {
            if (requested == ConfiguredTransport.Http)
            {
                foreach (var t in supported)
                    if (IsHttpVariant(t)) return true;
                return false;
            }
            return supported.Contains(requested);
        }

        private static ConfiguredTransport PickFallback(IReadOnlyList<ConfiguredTransport> supported, ConfiguredTransport requested)
        {
            if (requested == ConfiguredTransport.Http)
            {
                foreach (var t in supported)
                    if (IsHttpVariant(t)) return t;
            }
            else
            {
                foreach (var t in supported)
                    if (t == ConfiguredTransport.Stdio) return t;
            }
            return supported[0];
        }
    }
}
