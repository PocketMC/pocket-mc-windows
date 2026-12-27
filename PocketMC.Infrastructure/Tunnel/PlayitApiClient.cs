using PocketMC.Infrastructure.Configuration;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Infrastructure.Networking;
using PocketMC.Infrastructure.Telemetry;
using PocketMC.Application.Services.Shell;
using PocketMC.Domain.Models;
using PocketMC.Application.Services.Networking;

using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PocketMC.Infrastructure.Tunnel
{
    public class TunnelData : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(storage, value))
                return false;

            storage = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private string _id = string.Empty;
        public string Id { get => _id; set => SetProperty(ref _id, value); }

        private string? _name;
        public string? Name { get => _name; set => SetProperty(ref _name, value); }

        private int _port;
        public int Port { get => _port; set => SetProperty(ref _port, value); }

        private string _publicAddress = string.Empty;
        public string PublicAddress
        {
            get => _publicAddress;
            set
            {
                if (SetProperty(ref _publicAddress, value))
                {
                    OnPropertyChanged(nameof(HasPublicAddress));
                }
            }
        }

        private string? _numericAddress;
        public string? NumericAddress { get => _numericAddress; set => SetProperty(ref _numericAddress, value); }

        private string? _tunnelType;
        public string? TunnelType
        {
            get => _tunnelType;
            set
            {
                if (SetProperty(ref _tunnelType, value))
                {
                    OnPropertyChanged(nameof(TunnelTypeDisplay));
                    OnPropertyChanged(nameof(LimitErrorText));
                }
            }
        }

        private PortProtocol? _protocol;
        public PortProtocol? Protocol { get => _protocol; set => SetProperty(ref _protocol, value); }

        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set => SetProperty(ref _isEnabled, value); }

        private bool _hasAgentOrigin;
        public bool HasAgentOrigin { get => _hasAgentOrigin; set => SetProperty(ref _hasAgentOrigin, value); }

        private string? _agentId;
        public string? AgentId { get => _agentId; set => SetProperty(ref _agentId, value); }

        private string? _localIp;
        public string? LocalIp { get => _localIp; set => SetProperty(ref _localIp, value); }

        internal IReadOnlyList<PlayitAgentTunnelField> AgentConfigFields { get; set; } = Array.Empty<PlayitAgentTunnelField>();
        public bool HasPublicAddress => !string.IsNullOrEmpty(PublicAddress);
        public string TunnelTypeDisplay => TunnelType switch
        {
            "minecraft-java" => "Minecraft Java",
            "minecraft-bedrock" => "Minecraft Bedrock (RakNet)",
            "nethernet-with-signaling" => "Minecraft Bedrock (NetherNet)",
            "nethernet" => "NetherNet (Geyser / WaterdogPE)",
            "mc-simple-voice-chat" => "Simple Voice Chat",
            _ => TunnelType ?? "Unknown"
        };
        public string LimitErrorText => $"Tunnel Limit Reached for {TunnelTypeDisplay}";
    }

    public class PlayitAgentRundataResult
    {
        public bool Success { get; set; }
        public string? AgentId { get; set; }
        public bool HasPremium { get; set; }
        public string? AccountStatus { get; set; }
        public string? ErrorMessage { get; set; }
    }

    public class TunnelListResult
    {
        public bool Success { get; set; }
        public List<TunnelData> Tunnels { get; set; } = new();
        public string? ErrorMessage { get; set; }
        public bool IsTokenInvalid { get; set; }
        public bool RequiresClaim { get; set; }
    }

    public class TunnelCreateResult
    {
        public bool Success { get; set; }
        public string? TunnelId { get; set; }
        public string? ErrorMessage { get; set; }
        /// <summary>
        /// The raw TunnelCreateErrorV1 string returned by the API (e.g. "RequiresVerifiedAccount").
        /// Populated only on a "fail" status response.
        /// </summary>
        public string? ErrorCode { get; set; }
        public bool IsTokenInvalid { get; set; }
        public bool RequiresClaim { get; set; }

        public bool RequiresPlayitPremium =>
            ErrorCode is "RequiresPlayitPremium" or "RegionRequiresPlayitPremium" or "PublicPortRequiresPlayitPremium";

        /// <summary>
        /// True when the API rejected the creation because the account's tunnel limit was reached.
        /// </summary>
        public bool IsLimitError =>
            ErrorCode is "RequiresPlayitPremium" or "RegionRequiresPlayitPremium";

        /// <summary>
        /// Maps a raw TunnelCreateErrorV1 code to a human-readable message for display in AppDialog.
        /// </summary>
        public static string MapCreateError(string? errorCode)
        {
            return errorCode switch
            {
                "RequiresPlayitPremium" => "Tunnel limit reached. Upgrade to PlayIt.gg Premium to create more tunnels.",
                "RegionRequiresPlayitPremium" => "The selected region requires a PlayIt.gg Premium account.",
                "PublicPortRequiresPlayitPremium" => "A public port requires PlayIt.gg Premium.",
                "RequiresVerifiedAccount" => "Your PlayIt.gg account must be verified before creating tunnels.",
                "AgentVersionTooOld" => "The PlayIt.gg agent is out of date. Please update it and try again.",
                "AgentNotFound" => "PlayIt.gg agent not found. Please reconnect and try again.",
                "TunnelNameIsNotAscii" => "Tunnel name contains invalid characters. Use ASCII characters only.",
                "TunnelNameTooLong" => "Tunnel name is too long. Please shorten it and try again.",
                "RegionNotSupported" => "The selected region is not supported for this tunnel type.",
                "TunnelTypeBlockedOnRegion" => "This tunnel type is not available in the selected region.",
                "GatewayAlreadyHasTunnelType" => "A tunnel of this type already exists on this gateway.",
                "InvalidTunnelConfig" => "Invalid tunnel configuration. Please check your settings and try again.",
                _ => $"Tunnel creation failed: {errorCode ?? "unknown error"}. Please try again."
            };
        }
    }

    public enum SimpleVoiceChatTunnelMatchStatus
    {
        FoundReady,
        FoundDisabled,
        FoundPendingAllocation,
        FoundWrongPort,
        FoundDifferentAgent,
        Missing
    }

    public sealed record SimpleVoiceChatTunnelMatch(
        SimpleVoiceChatTunnelMatchStatus Status,
        TunnelData? Tunnel);

    /// <summary>
    /// Shared result type for tunnel management actions (rename, delete, enable, typeset, update).
    /// </summary>
    public class TunnelActionResult
    {
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }

        public static TunnelActionResult Ok() => new() { Success = true };
        public static TunnelActionResult Fail(string message) => new() { Success = false, ErrorMessage = message };
    }

    internal sealed class PlayitApiEnvelope<TData>
    {
        [JsonPropertyName("status")]
        public string Status { get; set; } = string.Empty;

        [JsonPropertyName("data")]
        public TData? Data { get; set; }

        [JsonPropertyName("message")]
        public JsonElement Message { get; set; }
    }

    internal sealed class PlayitApiTunnelListV1
    {
        [JsonPropertyName("tunnels")]
        public List<PlayitAccountTunnelV1> Tunnels { get; set; } = new();
    }

    internal sealed class PlayitAccountTunnelV1
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("tunnel_type")]
        public string? TunnelType { get; set; }

        [JsonPropertyName("user_enabled")]
        public bool UserEnabled { get; set; } = true;

        [JsonPropertyName("connect_addresses")]
        public List<PlayitConnectAddress> ConnectAddresses { get; set; } = new();

        [JsonPropertyName("origin")]
        public PlayitTunnelOriginV1? Origin { get; set; }

        [JsonPropertyName("public_allocations")]
        public List<PlayitPublicAllocation> PublicAllocations { get; set; } = new();
    }

    internal sealed class PlayitTunnelOriginV1
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        [JsonPropertyName("details")]
        public PlayitTunnelOriginDetails? Details { get; set; }

        [JsonPropertyName("data")]
        public PlayitTunnelOriginDetails? Data { get; set; }
    }

    internal sealed class PlayitTunnelOriginDetails
    {
        [JsonPropertyName("agent_id")]
        public string? AgentId { get; set; }

        [JsonPropertyName("config_data")]
        public PlayitAgentTunnelConfig? ConfigData { get; set; }

        [JsonPropertyName("config")]
        public PlayitAgentTunnelConfig? Config { get; set; }
    }

    internal sealed class PlayitAgentTunnelConfig
    {
        [JsonPropertyName("fields")]
        public List<PlayitAgentTunnelField> Fields { get; set; } = new();
    }

    internal sealed class PlayitAgentTunnelField
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("value")]
        public string Value { get; set; } = string.Empty;
    }

    internal sealed class PlayitConnectAddress
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        [JsonPropertyName("value")]
        public JsonElement Value { get; set; }
    }

    internal sealed class PlayitPublicAllocation
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        [JsonPropertyName("details")]
        public PlayitPortAllocationDetails? Details { get; set; }
    }

    internal sealed class PlayitPortAllocationDetails
    {
        [JsonPropertyName("ip")]
        public string? Ip { get; set; }

        [JsonPropertyName("port")]
        public int Port { get; set; }
    }

    public class PlayitApiClient
    {
        private static string BaseApiUrl => PocketMC.Infrastructure.Configuration.AppConfig.ProviderPlayitApi;
        private static readonly Regex SecretRegex = new(@"secret_key\s*=\s*""([^""]+)""", RegexOptions.Compiled);
        private readonly HttpClient _httpClient;
        private readonly ApplicationState _applicationState;
        private readonly SettingsManager _settingsManager;
        private readonly ILogger<PlayitApiClient> _logger;

        public PlayitApiClient(ApplicationState applicationState, SettingsManager settingsManager, ILogger<PlayitApiClient> logger, HttpClient? httpClient = null)
        {
            _applicationState = applicationState;
            _settingsManager = settingsManager;
            _logger = logger;
            _httpClient = httpClient ?? new HttpClient();
            if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
            {
                _httpClient.DefaultRequestHeaders.Add("User-Agent", $"{PocketMC.Infrastructure.Configuration.AppConfig.AppName}-Desktop/{PocketMC.Infrastructure.Configuration.AppConfig.AppVersion}");
            }

            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        }

        public PlayitPartnerConnection? GetPartnerConnection()
        {
            return _applicationState.Settings.PlayitPartnerConnection;
        }

        public string? GetAgentId()
        {
            return GetPartnerConnection()?.AgentId;
        }

        public bool HasPartnerConnection()
        {
            return !string.IsNullOrWhiteSpace(GetSecretKey());
        }

        public async Task<PlayitAgentRundataResult> GetAgentRundataAsync(CancellationToken cancellationToken = default)
        {
            string? secretKey = GetSecretKey();
            if (string.IsNullOrWhiteSpace(secretKey))
            {
                return new PlayitAgentRundataResult
                {
                    Success = false,
                    ErrorMessage = "No Playit secret key found."
                };
            }

            try
            {
                using HttpRequestMessage request = BuildAuthorizedRequest(HttpMethod.Post, "/v1/agents/rundata", secretKey, new { });
                using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    return new PlayitAgentRundataResult
                    {
                        Success = false,
                        ErrorMessage = $"Rundata returned HTTP {(int)response.StatusCode}"
                    };
                }

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;

                if (root.TryGetProperty("status", out JsonElement statusEl) && statusEl.GetString() == "success" &&
                    root.TryGetProperty("data", out JsonElement dataEl))
                {
                    string? agentId = dataEl.TryGetProperty("agent_id", out JsonElement agentIdEl) ? agentIdEl.GetString() : null;
                    bool hasPremium = false;
                    string? accountStatus = null;

                    if (dataEl.TryGetProperty("permissions", out JsonElement permEl))
                    {
                        if (permEl.TryGetProperty("has_premium", out JsonElement premEl)) hasPremium = premEl.GetBoolean();
                        if (permEl.TryGetProperty("account_status", out JsonElement accStatusEl)) accountStatus = accStatusEl.GetString();
                    }

                    if (!string.IsNullOrWhiteSpace(agentId))
                    {
                        SyncResolvedAgentId(agentId, secretKey, accountStatus);
                    }

                    return new PlayitAgentRundataResult
                    {
                        Success = true,
                        AgentId = agentId,
                        HasPremium = hasPremium,
                        AccountStatus = accountStatus
                    };
                }

                return new PlayitAgentRundataResult { Success = false, ErrorMessage = "Invalid rundata response structure." };
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to fetch Playit agent rundata.");
                return new PlayitAgentRundataResult { Success = false, ErrorMessage = ex.Message };
            }
        }

        public void SyncResolvedAgentId(string agentId, string? secretKey = null, string? accountStatus = null)
        {
            if (string.IsNullOrWhiteSpace(agentId)) return;

            var currentConn = _applicationState.Settings.PlayitPartnerConnection;
            if (currentConn != null && currentConn.AgentId == agentId && !string.IsNullOrWhiteSpace(currentConn.AgentSecretKey))
            {
                return;
            }

            var settings = _settingsManager.Load();
            secretKey ??= GetSecretKey();

            settings.PlayitPartnerConnection = new PlayitPartnerConnection
            {
                AgentId = agentId,
                AgentSecretKey = secretKey ?? currentConn?.AgentSecretKey,
                AccountId = currentConn?.AccountId,
                ConnectedEmail = currentConn?.ConnectedEmail,
                Platform = "windows",
                AgentVersion = currentConn?.AgentVersion ?? PlayitRuntimeManifest.TargetVersion,
                ConnectedAtUtc = currentConn?.ConnectedAtUtc ?? DateTimeOffset.UtcNow
            };

            _settingsManager.Save(settings);
            _applicationState.ApplySettings(settings);
            _logger.LogInformation("Successfully synced Playit Agent ID ({AgentId}) into settings.", agentId);
        }

        public string? GetSecretKey()
        {
            string? storedSecret = GetPartnerConnection()?.AgentSecretKey;
            if (!string.IsNullOrWhiteSpace(storedSecret))
            {
                return storedSecret;
            }

            string tomlPath = _settingsManager.GetPlayitTomlPath(_applicationState.Settings);
            if (!File.Exists(tomlPath))
            {
                return null;
            }

            try
            {
                string content = File.ReadAllText(tomlPath);
                Match match = SecretRegex.Match(content);
                return match.Success ? match.Groups[1].Value : null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read playit secret.");
                return null;
            }
        }

        public async Task<TunnelListResult> GetTunnelsAsync()
        {
            string? secretKey = GetSecretKey();
            if (string.IsNullOrWhiteSpace(secretKey))
            {
                return new TunnelListResult
                {
                    Success = false,
                    ErrorMessage = "PocketMC is not connected to a Playit agent yet.",
                    RequiresClaim = true
                };
            }

            if (string.IsNullOrWhiteSpace(GetPartnerConnection()?.AgentId))
            {
                _ = Task.Run(async () =>
                {
                    try { await GetAgentRundataAsync(); }
                    catch (Exception ex) { _logger.LogDebug(ex, "Failed background rundata resolution during GetTunnelsAsync."); }
                });
            }

            try
            {
                using HttpRequestMessage request = BuildAuthorizedRequest(HttpMethod.Post, "/v1/tunnels/list", secretKey, new { });
                using HttpResponseMessage response = await _httpClient.SendAsync(request);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    return new TunnelListResult
                    {
                        Success = false,
                        ErrorMessage = "The saved Playit credentials were rejected.",
                        IsTokenInvalid = true
                    };
                }

                response.EnsureSuccessStatusCode();
                PlayitApiEnvelope<PlayitApiTunnelListV1>? apiResponse =
                    JsonSerializer.Deserialize<PlayitApiEnvelope<PlayitApiTunnelListV1>>(await response.Content.ReadAsStringAsync());

                List<TunnelData> normalizedTunnels = apiResponse?.Data?.Tunnels?
                    .Select(NormalizeTunnel)
                    .Where(tunnel => tunnel != null)
                    .Cast<TunnelData>()
                    .ToList()
                    ?? new List<TunnelData>();

                foreach (TunnelData tunnel in normalizedTunnels)
                {
                    _logger.LogDebug(
                        "Playit tunnel normalized: Id={TunnelId}, Name={TunnelName}, Type={TunnelType}, LocalPort={LocalPort}, Protocol={Protocol}, Enabled={Enabled}, HasPublicAddress={HasPublicAddress}, HasAgentOrigin={HasAgentOrigin}, HasAgentId={HasAgentId}",
                        tunnel.Id,
                        tunnel.Name,
                        tunnel.TunnelType,
                        tunnel.Port,
                        tunnel.Protocol,
                        tunnel.IsEnabled,
                        !string.IsNullOrWhiteSpace(tunnel.PublicAddress),
                        tunnel.HasAgentOrigin,
                        !string.IsNullOrWhiteSpace(tunnel.AgentId));
                }

                if (string.IsNullOrWhiteSpace(GetAgentId()))
                {
                    string? foundAgentId = normalizedTunnels
                        .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.AgentId))?.AgentId;
                    if (!string.IsNullOrWhiteSpace(foundAgentId))
                    {
                        SaveAgentId(foundAgentId);
                    }
                }

                return new TunnelListResult
                {
                    Success = true,
                    Tunnels = normalizedTunnels
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to list Playit tunnels.");
                return new TunnelListResult
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }
        }

        public static TunnelData? FindTunnelForRequest(IEnumerable<TunnelData> tunnels, PortCheckRequest request, string? currentAgentId = null)
        {
            bool isSimpleVoiceChat = request.BindingRole == PortBindingRole.SimpleVoiceChat ||
                                     request.Engine == PortEngine.SimpleVoiceChat;

            if (isSimpleVoiceChat)
            {
                SimpleVoiceChatTunnelMatch match = FindSimpleVoiceChatTunnelStatus(tunnels, request.Port);
                return match.Status == SimpleVoiceChatTunnelMatchStatus.FoundReady
                    ? match.Tunnel
                    : null;
            }

            if (BedrockTunnelCompatibility.IsBds(request) && request.UseBedrockNetherNet)
            {
                if (string.IsNullOrWhiteSpace(currentAgentId)) return null;
                if (request.InstanceId.HasValue)
                {
                    var owned = FindNamedNetherNetTunnels(tunnels, request);
                    return owned.Length == 1 && owned[0].Port == request.Port &&
                        IsCompatibleNetherNetOrigin(owned[0], currentAgentId) ? owned[0] : null;
                }
                // Non-instance callers can inspect matching ports, but real instance flows
                // must never borrow another PocketMC server's address.
                return tunnels.FirstOrDefault(t => t.Port == request.Port &&
                    IsCompatibleNetherNetOrigin(t, currentAgentId));
            }

            IEnumerable<TunnelData> candidates = tunnels.Where(t =>
                t.Port == request.Port &&
                !string.Equals(t.TunnelType, BedrockTunnelCompatibility.NetherNetTunnelType, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(t.TunnelType, "nethernet", StringComparison.OrdinalIgnoreCase) &&
                (!t.Protocol.HasValue || ProtocolsOverlap(t.Protocol.Value, request.Protocol)) &&
                (!BedrockTunnelCompatibility.IsBds(request) ||
                    string.Equals(t.TunnelType, "minecraft-bedrock", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(t.TunnelType, "udp", StringComparison.OrdinalIgnoreCase)));

            return candidates.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.PublicAddress))
                ?? candidates.FirstOrDefault();
        }

        internal static string NetherNetTunnelName(PortCheckRequest request) => request.InstanceId.HasValue
            ? $"pocketmc-{request.InstanceId.Value:N}-nethernet"
            : $"pocketmc-nethernet-{request.Port}";

        internal static TunnelData[] FindNamedNetherNetTunnels(IEnumerable<TunnelData> tunnels, PortCheckRequest request) =>
            tunnels.Where(t => string.Equals(t.Name, NetherNetTunnelName(request), StringComparison.OrdinalIgnoreCase)).ToArray();

        internal static bool IsManagedNetherNetName(string? name) =>
            name is { Length: 51 } && name.StartsWith("pocketmc-", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith("-nethernet", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(name.Substring(9, 32), "N", out _);

        internal static bool IsCompatibleNetherNetOrigin(TunnelData t, string? currentAgentId) =>
            !string.IsNullOrWhiteSpace(currentAgentId) && t.IsEnabled && t.HasAgentOrigin &&
            string.Equals(t.AgentId, currentAgentId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(t.LocalIp, "127.0.0.1", StringComparison.Ordinal) &&
            string.Equals(t.TunnelType, BedrockTunnelCompatibility.NetherNetTunnelType, StringComparison.Ordinal);

        public static TunnelData? FindHttpTunnelForPort(IEnumerable<TunnelData> tunnels, int localPort)
        {
            return tunnels
                .Where(tunnel =>
                    tunnel.Port == localPort &&
                    tunnel.IsEnabled &&
                    !string.IsNullOrWhiteSpace(tunnel.PublicAddress) &&
                    IsHttpTunnelType(tunnel.TunnelType))
                .OrderByDescending(tunnel =>
                    string.Equals(tunnel.TunnelType, "https", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
        }

        public static SimpleVoiceChatTunnelMatch FindSimpleVoiceChatTunnelStatus(
            IEnumerable<TunnelData> tunnels,
            int localPort,
            string? currentAgentId = null)
        {
            List<TunnelData> voiceTunnels = tunnels
                .Where(t => string.Equals(t.TunnelType, "mc-simple-voice-chat", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (voiceTunnels.Count == 0)
            {
                return new SimpleVoiceChatTunnelMatch(SimpleVoiceChatTunnelMatchStatus.Missing, null);
            }

            List<TunnelData> samePort = voiceTunnels
                .Where(t => t.Port == localPort &&
                            (!t.Protocol.HasValue || ProtocolsOverlap(t.Protocol.Value, PortProtocol.Udp)))
                .ToList();

            if (samePort.Count == 0)
            {
                return new SimpleVoiceChatTunnelMatch(SimpleVoiceChatTunnelMatchStatus.FoundWrongPort, voiceTunnels[0]);
            }

            if (!string.IsNullOrWhiteSpace(currentAgentId))
            {
                List<TunnelData> currentAgentMatches = samePort
                    .Where(t => !t.HasAgentOrigin ||
                                string.IsNullOrWhiteSpace(t.AgentId) ||
                                string.Equals(t.AgentId, currentAgentId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (currentAgentMatches.Count == 0)
                {
                    return new SimpleVoiceChatTunnelMatch(SimpleVoiceChatTunnelMatchStatus.FoundDifferentAgent, samePort[0]);
                }

                samePort = currentAgentMatches;
            }

            TunnelData? ready = samePort.FirstOrDefault(t =>
                t.IsEnabled &&
                !string.IsNullOrWhiteSpace(t.PublicAddress));
            if (ready != null)
            {
                return new SimpleVoiceChatTunnelMatch(SimpleVoiceChatTunnelMatchStatus.FoundReady, ready);
            }

            TunnelData? disabled = samePort.FirstOrDefault(t => !t.IsEnabled);
            if (disabled != null)
            {
                return new SimpleVoiceChatTunnelMatch(SimpleVoiceChatTunnelMatchStatus.FoundDisabled, disabled);
            }

            TunnelData? pending = samePort.FirstOrDefault(t => t.IsEnabled);
            if (pending != null)
            {
                return new SimpleVoiceChatTunnelMatch(SimpleVoiceChatTunnelMatchStatus.FoundPendingAllocation, pending);
            }

            return new SimpleVoiceChatTunnelMatch(SimpleVoiceChatTunnelMatchStatus.Missing, null);
        }

        /// <summary>
        /// Automatically creates a PlayIt tunnel via the v1/tunnels/create API.
        /// </summary>
        /// <param name="tunnelName">A human-readable name for the tunnel (e.g. "my-server-minecraft-java").</param>
        /// <param name="tunnelType">The PlayIt tunnel type, such as "minecraft-java", "minecraft-bedrock", or "mc-simple-voice-chat".</param>
        /// <param name="localPort">The local server port to route traffic to.</param>
        /// <returns>A <see cref="TunnelCreateResult"/> indicating success/failure and the created tunnel ID.</returns>
        public async Task<TunnelCreateResult> CreateTunnelAsync(string tunnelName, string tunnelType, int localPort)
        {
            return await CreateTunnelAsync(tunnelName, tunnelType, localPort, "global", enabled: true);
        }

        public async Task<TunnelCreateResult> CreateHttpTunnelAsync(string tunnelName, int localPort)
        {
            return await CreateTunnelAsync(tunnelName, "https", localPort, "global", enabled: true);
        }

        /// <summary>
        /// Creates a PlayIt tunnel with the specified region and enabled state via v1/tunnels/create.
        /// </summary>
        public async Task<TunnelCreateResult> CreateTunnelAsync(string tunnelName, string tunnelType, int localPort, string region, bool enabled)
        {
            var payload = new
            {
                name = tunnelName,
                protocol = new { type = "tunnel-type", details = tunnelType },
                origin = BuildAgentOrigin(localPort, tunnelType),
                endpoint = BuildRegionEndpoint(region),
                enabled
            };

            return await SendCreateTunnelAsync(payload);
        }

        private async Task<TunnelCreateResult> SendCreateTunnelAsync(object payload)
        {
            string? secretKey = GetSecretKey();
            if (string.IsNullOrWhiteSpace(secretKey))
            {
                return new TunnelCreateResult
                {
                    Success = false,
                    ErrorMessage = "PocketMC is not connected to a Playit agent yet.",
                    RequiresClaim = true
                };
            }

            try
            {
                using HttpRequestMessage request = BuildAuthorizedRequest(HttpMethod.Post, "/v1/tunnels/create", secretKey, payload);
                using HttpResponseMessage response = await _httpClient.SendAsync(request);

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    return new TunnelCreateResult
                    {
                        Success = false,
                        ErrorMessage = "The saved Playit credentials were rejected.",
                        IsTokenInvalid = true
                    };
                }

                string body = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Playit tunnel creation failed with HTTP {StatusCode}: {Body}", (int)response.StatusCode, body);
                    return new TunnelCreateResult
                    {
                        Success = false,
                        ErrorMessage = $"Playit API returned HTTP {(int)response.StatusCode}."
                    };
                }

                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;

                string status = root.TryGetProperty("status", out JsonElement statusEl) ? statusEl.GetString() ?? "" : "";

                if (status == "success" && root.TryGetProperty("data", out JsonElement data))
                {
                    string? createdId = data.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() : null;
                    return new TunnelCreateResult { Success = true, TunnelId = createdId };
                }

                if (status == "fail" && root.TryGetProperty("data", out JsonElement failData))
                {
                    string failMessage = failData.ValueKind == JsonValueKind.String
                        ? failData.GetString() ?? "Unknown error"
                        : failData.ToString();
                    return new TunnelCreateResult
                    {
                        Success = false,
                        ErrorMessage = TunnelCreateResult.MapCreateError(failMessage),
                        ErrorCode = failMessage
                    };
                }

                return new TunnelCreateResult { Success = false, ErrorMessage = $"Unexpected API response: {body}" };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to create Playit tunnel.");
                return new TunnelCreateResult { Success = false, ErrorMessage = ex.Message };
            }
        }

        private object BuildAgentOrigin(int localPort, string tunnelType)
        {
            string? agentId = GetAgentId();
            if (string.IsNullOrWhiteSpace(agentId))
            {
                _logger.LogWarning("Creating Playit tunnel but Agent ID is missing from settings.");
            }

            object[] fields;
            if (string.Equals(tunnelType, BedrockTunnelCompatibility.NetherNetTunnelType, StringComparison.Ordinal))
            {
                fields = new[]
                {
                    new { name = "local_port", value = localPort.ToString() },
                    new { name = "local_ip", value = "127.0.0.1" }
                };
            }
            else if (IsHttpTunnelType(tunnelType))
            {
                fields = new[]
                {
                    new { name = "http_port", value = localPort.ToString() },
                    new { name = "https_port", value = "443" }
                };
            }
            else
            {
                fields = new[]
                {
                    new { name = "local_port", value = localPort.ToString() }
                };
            }

            return new
            {
                type = "agent",
                data = new
                {
                    agent_id = agentId,
                    config = new
                    {
                        fields
                    }
                }
            };
        }

        private static object BuildRegionEndpoint(string region)
        {
            return new
            {
                type = "region",
                details = new { region, port = (int?)null }
            };
        }

        private HttpRequestMessage BuildAuthorizedRequest(HttpMethod method, string relativePath, string secretKey, object payload)
        {
            HttpRequestMessage request = new(method, new Uri(new Uri(BaseApiUrl), relativePath));
            request.Headers.Authorization = new AuthenticationHeaderValue("Agent-Key", secretKey);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            return request;
        }

        private static TunnelData? NormalizeTunnel(PlayitAccountTunnelV1 tunnel)
        {
            int? localPort = ExtractLocalPort(tunnel.Origin);
            bool usesNetherNetSignaling = string.Equals(tunnel.TunnelType, BedrockTunnelCompatibility.NetherNetTunnelType, StringComparison.OrdinalIgnoreCase);
            string? publicAddress = usesNetherNetSignaling ? ExtractNetherNetSignalingAddress(tunnel) : ExtractPublicAddress(tunnel);

            // Allow tunnels without a resolved port (e.g. newly created / disabled)
            // but keep port = 0 as a signal they lack config data.
            return new TunnelData
            {
                Id = tunnel.Id,
                Name = tunnel.Name,
                Port = localPort ?? 0,
                PublicAddress = publicAddress ?? string.Empty,
                NumericAddress = usesNetherNetSignaling ? null : ExtractNumericAddress(tunnel),
                TunnelType = tunnel.TunnelType,
                Protocol = InferProtocol(tunnel.TunnelType),
                IsEnabled = tunnel.UserEnabled,
                HasAgentOrigin = tunnel.Origin?.Type == "agent",
                AgentId = ExtractAgentId(tunnel.Origin),
                LocalIp = ExtractLocalIp(tunnel.Origin),
                AgentConfigFields = EnumerateOriginFields(tunnel.Origin).ToArray()
            };
        }

        private static int? ExtractLocalPort(PlayitTunnelOriginV1? origin)
        {
            return FindPortByFieldName(origin, IsExactLocalPortField)
                ?? FindPortByFieldName(origin, IsAcceptedPortField)
                ?? FindPortByFieldName(origin, fieldName => fieldName.Contains("port", StringComparison.OrdinalIgnoreCase));
        }

        private static string? ExtractLocalIp(PlayitTunnelOriginV1? origin)
        {
            foreach (PlayitAgentTunnelField field in EnumerateOriginFields(origin))
            {
                if (string.Equals(field.Name, "local_ip", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(field.Name, "local_address", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(field.Name, "local-ip", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(field.Name, "localAddress", StringComparison.OrdinalIgnoreCase))
                {
                    return field.Value;
                }
            }

            return null;
        }

        private static string? ExtractAgentId(PlayitTunnelOriginV1? origin)
        {
            return string.IsNullOrWhiteSpace(origin?.Details?.AgentId)
                ? origin?.Data?.AgentId
                : origin.Details.AgentId;
        }

        private static int? FindPortByFieldName(PlayitTunnelOriginV1? origin, Func<string, bool> predicate)
        {
            foreach (PlayitAgentTunnelField field in EnumerateOriginFields(origin))
            {
                if (predicate(field.Name) &&
                    int.TryParse(field.Value, out int parsedPort) &&
                    parsedPort is >= 1 and <= 65535)
                {
                    return parsedPort;
                }
            }

            return null;
        }

        private static bool IsExactLocalPortField(string fieldName)
        {
            return string.Equals(fieldName, "local_port", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAcceptedPortField(string fieldName)
        {
            return string.Equals(fieldName, "port", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(fieldName, "local-port", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(fieldName, "localPort", StringComparison.OrdinalIgnoreCase);
        }

        private static IEnumerable<PlayitAgentTunnelField> EnumerateOriginFields(PlayitTunnelOriginV1? origin)
        {
            if (origin == null)
            {
                yield break;
            }

            foreach (PlayitTunnelOriginDetails? container in new[] { origin.Details, origin.Data })
            {
                if (container?.ConfigData?.Fields != null)
                {
                    foreach (PlayitAgentTunnelField field in container.ConfigData.Fields)
                    {
                        yield return field;
                    }
                }

                if (container?.Config?.Fields != null)
                {
                    foreach (PlayitAgentTunnelField field in container.Config.Fields)
                    {
                        yield return field;
                    }
                }
            }
        }

        // Playit direct BDS routes HTTP signaling by hostname on 19132; its allocated
        // public port is for the gameplay transport, not the Minecraft join address.
        private static string? ExtractNetherNetSignalingAddress(PlayitAccountTunnelV1 tunnel)
        {
            foreach (PlayitConnectAddress address in tunnel.ConnectAddresses)
            {
                if (!TryExtractDisplayAddress(address, out string? displayAddress) ||
                    string.IsNullOrWhiteSpace(displayAddress) ||
                    !Uri.TryCreate("http://" + displayAddress, UriKind.Absolute, out Uri? uri) ||
                    uri.HostNameType != UriHostNameType.Dns ||
                    uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" ||
                    uri.Query.Length != 0 || uri.Fragment.Length != 0)
                {
                    continue;
                }

                return $"{uri.IdnHost}:19132";
            }

            // A numeric allocation cannot identify the hostname-routed signaling service.
            return null;
        }

        private static string? ExtractPublicAddress(PlayitAccountTunnelV1 tunnel)
        {
            foreach (PlayitConnectAddress address in tunnel.ConnectAddresses)
            {
                if (TryExtractDisplayAddress(address, out string? displayAddress) && !string.IsNullOrWhiteSpace(displayAddress))
                {
                    return displayAddress;
                }
            }

            PlayitPortAllocationDetails? allocation = tunnel.PublicAllocations
                .FirstOrDefault(x => x.Details != null)?.Details;
            if (!string.IsNullOrWhiteSpace(allocation?.Ip))
            {
                return $"{allocation.Ip}:{allocation.Port}";
            }

            return null;
        }

        private static string? ExtractNumericAddress(PlayitAccountTunnelV1 tunnel)
        {
            PlayitPortAllocationDetails? allocation = tunnel.PublicAllocations
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Details?.Ip))?.Details;
            return allocation == null ? null : $"{allocation.Ip}:{allocation.Port}";
        }

        private static bool TryExtractDisplayAddress(PlayitConnectAddress address, out string? displayAddress)
        {
            displayAddress = null;
            JsonElement value = address.Value;

            if (value.ValueKind == JsonValueKind.String)
            {
                displayAddress = value.GetString();
                return true;
            }

            if (value.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            switch (address.Type)
            {
                case "domain":
                case "auto":
                    displayAddress = BuildDisplayAddress(value);
                    return true;

                case "addr4":
                case "addr6":
                    displayAddress = BuildDisplayAddress(value);
                    return true;

                case "ip4":
                case "ip6":
                    displayAddress = BuildDisplayAddress(value);
                    return true;

                default:
                    displayAddress = BuildDisplayAddress(value);
                    return !string.IsNullOrWhiteSpace(displayAddress);
            }
        }

        private static string? BuildDisplayAddress(JsonElement value)
        {
            string? host = GetStringProperty(value, "address")
                ?? GetStringProperty(value, "host")
                ?? GetStringProperty(value, "hostname")
                ?? GetStringProperty(value, "domain")
                ?? GetStringProperty(value, "ip");

            if (string.IsNullOrWhiteSpace(host))
            {
                return null;
            }

            string? port = GetStringProperty(value, "port")
                ?? GetStringProperty(value, "default_port");

            if (string.IsNullOrWhiteSpace(port) || AddressAlreadyHasPort(host))
            {
                return host;
            }

            return $"{host}:{port}";
        }

        private static string? GetStringProperty(JsonElement value, string propertyName)
        {
            if (!value.TryGetProperty(propertyName, out JsonElement property))
            {
                return null;
            }

            return property.ValueKind switch
            {
                JsonValueKind.String => property.GetString(),
                JsonValueKind.Number when property.TryGetInt32(out int numericValue) => numericValue.ToString(),
                _ => null
            };
        }

        private static bool AddressAlreadyHasPort(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                return false;
            }

            if (address.StartsWith("[", StringComparison.Ordinal))
            {
                int closingBracket = address.IndexOf(']');
                return closingBracket >= 0 &&
                       closingBracket + 1 < address.Length &&
                       address[closingBracket + 1] == ':';
            }

            int lastColon = address.LastIndexOf(':');
            if (lastColon < 0 || lastColon == address.Length - 1)
            {
                return false;
            }

            if (address.IndexOf(':') != lastColon)
            {
                return true;
            }

            return int.TryParse(address[(lastColon + 1)..], out _);
        }

        private static PortProtocol? InferProtocol(string? tunnelType)
        {
            if (string.IsNullOrWhiteSpace(tunnelType))
            {
                return null;
            }

            if (string.Equals(tunnelType, BedrockTunnelCompatibility.NetherNetTunnelType, StringComparison.OrdinalIgnoreCase))
                return PortProtocol.TcpAndUdp;

            if (IsHttpTunnelType(tunnelType))
            {
                return PortProtocol.Tcp;
            }

            if (tunnelType.Contains("bedrock", StringComparison.OrdinalIgnoreCase) ||
                tunnelType.Contains("simple-voice-chat", StringComparison.OrdinalIgnoreCase) ||
                tunnelType.Contains("udp", StringComparison.OrdinalIgnoreCase))
            {
                return PortProtocol.Udp;
            }

            if (tunnelType.Contains("java", StringComparison.OrdinalIgnoreCase) ||
                tunnelType.Contains("tcp", StringComparison.OrdinalIgnoreCase))
            {
                return PortProtocol.Tcp;
            }

            return null;
        }

        private static bool ProtocolsOverlap(PortProtocol left, PortProtocol right)
        {
            return left == PortProtocol.TcpAndUdp ||
                   right == PortProtocol.TcpAndUdp ||
                   left == right;
        }

        private static bool IsHttpTunnelType(string? tunnelType) =>
            string.Equals(tunnelType, "https", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tunnelType, "http", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tunnelType, "http-proxy", StringComparison.OrdinalIgnoreCase);

        // â”€â”€â”€ Tunnel management actions â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

        /// <summary>
        /// Sends an authorized POST to the given path and interprets the standard
        /// success / fail / error envelope. Returns <see cref="TunnelActionResult"/>.
        /// </summary>
        private async Task<TunnelActionResult> PostActionAsync(string path, object payload)
        {
            string? secretKey = GetSecretKey();
            if (string.IsNullOrWhiteSpace(secretKey))
            {
                return TunnelActionResult.Fail("PocketMC is not connected to a Playit agent.");
            }

            try
            {
                using HttpRequestMessage request = BuildAuthorizedRequest(HttpMethod.Post, path, secretKey, payload);
                using HttpResponseMessage response = await _httpClient.SendAsync(request);

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    return TunnelActionResult.Fail("The saved Playit credentials were rejected.");
                }

                string body = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Playit action {Path} failed with HTTP {StatusCode}: {Body}", path, (int)response.StatusCode, body);
                    return TunnelActionResult.Fail($"Playit API returned HTTP {(int)response.StatusCode}.");
                }

                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;

                string status = root.TryGetProperty("status", out JsonElement statusEl) ? statusEl.GetString() ?? "" : "";

                if (status == "success")
                {
                    return TunnelActionResult.Ok();
                }

                if (status == "fail" && root.TryGetProperty("data", out JsonElement failData))
                {
                    string failMessage = failData.ValueKind == JsonValueKind.String
                        ? failData.GetString() ?? "Unknown error"
                        : failData.ToString();
                    return TunnelActionResult.Fail(failMessage);
                }

                return TunnelActionResult.Fail($"Unexpected API response: {body}");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Playit action {Path} failed.", path);
                return TunnelActionResult.Fail(ex.Message);
            }
        }

        /// <summary>Renames a tunnel. Path: /tunnels/rename.</summary>
        public Task<TunnelActionResult> RenameTunnelAsync(string tunnelId, string newName)
            => PostActionAsync("/tunnels/rename", new { tunnel_id = tunnelId, name = newName });

        /// <summary>Deletes a tunnel. Path: /tunnels/delete.</summary>
        public Task<TunnelActionResult> DeleteTunnelAsync(string tunnelId)
            => PostActionAsync("/tunnels/delete", new { tunnel_id = tunnelId });

        /// <summary>Enables or disables a tunnel. Path: /tunnels/enable.</summary>
        public Task<TunnelActionResult> EnableTunnelAsync(string tunnelId, bool enabled)
            => PostActionAsync("/tunnels/enable", new { tunnel_id = tunnelId, enabled });

        /// <summary>Changes only the local port of an existing, enabled direct BDS tunnel.
        /// Preserve all other schema fields and never reassign its agent.</summary>
        internal async Task<TunnelActionResult> RebindNetherNetTunnelAsync(TunnelData tunnel, int newPort)
        {
            if (!IsCompatibleNetherNetOrigin(tunnel, GetAgentId()) || newPort is < 1 or > 65535 ||
                !IsManagedNetherNetName(tunnel.Name))
                return TunnelActionResult.Fail("The NetherNet tunnel is not an eligible managed tunnel.");

            var groups = tunnel.AgentConfigFields.GroupBy(f => f.Name, StringComparer.Ordinal).ToArray();
            if (groups.Any(g => g.Select(f => f.Value).Distinct(StringComparer.Ordinal).Count() != 1) ||
                !groups.Any(g => g.Key == "local_port") || !groups.Any(g => g.Key == "local_ip"))
                return TunnelActionResult.Fail("The existing NetherNet tunnel configuration is incomplete or ambiguous.");

            string? secretKey = GetSecretKey();
            if (string.IsNullOrWhiteSpace(secretKey))
                return TunnelActionResult.Fail("PocketMC is not connected to a Playit agent.");
            var fields = groups.Select(g => new { name = g.Key,
                value = g.Key == "local_port" ? newPort.ToString(System.Globalization.CultureInfo.InvariantCulture) : g.First().Value }).ToArray();
            try
            {
                // This versioned schema endpoint preserves the signaling tunnel's other settings.
                using HttpRequestMessage message = BuildAuthorizedRequest(HttpMethod.Post, "/v1/tunnels/config", secretKey,
                    new { tunnel_id = tunnel.Id, new_agent_id = (string?)null, new_config = new { fields } });
                using HttpResponseMessage response = await _httpClient.SendAsync(message);
                if (!response.IsSuccessStatusCode)
                    return TunnelActionResult.Fail($"Playit rejected the NetherNet configuration (HTTP {(int)response.StatusCode}).");
                using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return body.RootElement.TryGetProperty("status", out JsonElement status) && status.GetString() == "success"
                    ? TunnelActionResult.Ok() : TunnelActionResult.Fail("Playit did not confirm the NetherNet configuration change.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning("NetherNet configuration request failed: {ErrorType}", ex.GetType().Name);
                return TunnelActionResult.Fail("Playit did not confirm the NetherNet configuration change.");
            }
        }

        /// <summary>Updates the local address / port / enabled state. Path: /tunnels/update.</summary>
        public Task<TunnelActionResult> UpdateTunnelAsync(string tunnelId, string localIp, int? localPort, string? agentId, bool enabled)
            => PostActionAsync("/tunnels/update", new { tunnel_id = tunnelId, local_ip = localIp, local_port = localPort, agent_id = agentId, enabled });

        private void SaveAgentId(string agentId)
        {
            if (string.IsNullOrWhiteSpace(agentId))
            {
                return;
            }

            PlayitPartnerConnection? connection = GetPartnerConnection();
            if (connection == null)
            {
                connection = new PlayitPartnerConnection { AgentId = agentId };
                _applicationState.Settings.PlayitPartnerConnection = connection;
            }
            else
            {
                if (string.Equals(connection.AgentId, agentId, StringComparison.Ordinal))
                {
                    return;
                }
                connection.AgentId = agentId;
            }

            try
            {
                _settingsManager.Save(_applicationState.Settings);
                _logger.LogInformation("Saved recovered Playit Agent ID: {AgentId}", agentId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to save the PlayIt Agent ID.");
            }
        }
    }
}
