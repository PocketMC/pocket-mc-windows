using PocketMC.Domain.Models;
using PocketMC.Application.Services.Networking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Infrastructure.Networking;

namespace PocketMC.Infrastructure.Tunnel
{
    /// <summary>
    /// Result of attempting to resolve a tunnel for a server instance on start.
    /// </summary>
    public class TunnelResolutionResult
    {
        public enum TunnelStatus
        {
            /// <summary>Tunnel exists — public address is available.</summary>
            Found,
            /// <summary>Tunnel exists, but Playit has not returned a public address yet.</summary>
            FoundPendingAllocation,
            /// <summary>Tunnel was automatically created and its address is available.</summary>
            AutoCreated,
            /// <summary>Tunnel limit hit (4/4) — user must delete or change port.</summary>
            LimitReached,
            /// <summary>API call failed or token invalid — non-blocking warning.</summary>
            Error,
            /// <summary>Agent is not running or not claimed.</summary>
            AgentOffline
        }

        public TunnelStatus Status { get; set; }
        public string? PublicAddress { get; set; }
        public string? NumericAddress { get; set; }
        public string? TunnelId { get; set; }
        public string? ErrorMessage { get; set; }
        public bool IsTokenInvalid { get; set; }
        public bool RequiresClaim { get; set; }
        public IReadOnlyList<TunnelData> ExistingTunnels { get; set; } = Array.Empty<TunnelData>();
        public PortFailureCode FailureCode { get; set; } = PortFailureCode.None;

        /// <summary>
        /// When set, indicates the failure was specifically from a v1_tunnels_create call.
        /// Contains the raw TunnelCreateErrorV1 code from the API.
        /// </summary>
        public string? CreateErrorCode { get; set; }

        public PortCheckResult? ToPortCheckResult(PortCheckRequest request)
        {
            PortFailureCode failureCode = FailureCode == PortFailureCode.None
                ? ClassifyFailureCode()
                : FailureCode;

            if (failureCode == PortFailureCode.None)
            {
                return null;
            }

            return new PortCheckResult(
                request,
                isSuccessful: false,
                canBindLocally: true,
                failureCode: failureCode,
                failureMessage: ErrorMessage ?? BuildDefaultFailureMessage(failureCode, request));
        }

        private PortFailureCode ClassifyFailureCode()
        {
            return Status switch
            {
                TunnelStatus.LimitReached => PortFailureCode.TunnelLimitReached,
                TunnelStatus.AgentOffline => PortFailureCode.PlayitAgentOffline,
                TunnelStatus.FoundPendingAllocation => PortFailureCode.PublicReachabilityFailure,
                TunnelStatus.Error when IsTokenInvalid => PortFailureCode.PlayitTokenInvalid,
                TunnelStatus.Error when RequiresClaim => PortFailureCode.PlayitClaimRequired,
                TunnelStatus.Error => PortFailureCode.PublicReachabilityFailure,
                _ => PortFailureCode.None
            };
        }

        private static string BuildDefaultFailureMessage(PortFailureCode failureCode, PortCheckRequest request)
        {
            return failureCode switch
            {
                PortFailureCode.TunnelLimitReached => $"No Playit tunnel slots are available for {request.DisplayName} port {request.Port}.",
                PortFailureCode.PlayitAgentOffline => "The Playit agent is not connected.",
                PortFailureCode.PlayitTokenInvalid => "The Playit agent token is invalid or expired.",
                PortFailureCode.PlayitClaimRequired => "PocketMC needs a linked Playit agent before tunnel resolution can continue.",
                PortFailureCode.PublicReachabilityFailure => $"PocketMC could not resolve a public Playit address for {request.DisplayName} port {request.Port}.",
                _ => $"Tunnel resolution failed for port {request.Port}."
            };
        }
    }

    /// <summary>
    /// Orchestrates tunnel resolution on every server start.
    /// </summary>
    public class TunnelService
    {
        private readonly PlayitApiClient _apiClient;
        private readonly PlayitAgentService _agentService;
        private readonly ILogger<TunnelService> _logger;
        // A timed-out POST may have been accepted by Playit. Never submit a second automatic request
        // for the same agent and instance in this session, even if the next list has not caught up.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Agent, string Owner), byte> _netherNetAttempts = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Agent, string Tunnel, int Port), byte> _netherNetRebindAttempts = new();

        public TunnelService(PlayitApiClient apiClient, PlayitAgentService agentService, ILogger<TunnelService> logger)
        {
            _apiClient = apiClient;
            _agentService = agentService;
            _logger = logger;
        }

        /// <summary>
        /// Resolves the tunnel address for a server instance's port.
        /// Called before every server start.
        /// </summary>
        public async Task<TunnelResolutionResult> ResolveTunnelAsync(int serverPort)
        {
            return await ResolveTunnelAsync(new PortCheckRequest(serverPort));
        }

        public async Task<TunnelResolutionResult> ResolveTunnelAsync(PortCheckRequest request)
        {
            return await ResolveTunnelAsync(request, allowAutoCreate: true);
        }

        public async Task<TunnelResolutionResult> ResolveTunnelAsync(PortCheckRequest request, bool allowAutoCreate)
        {
            if (BedrockTunnelCompatibility.GetTunnelWarning(request) is string transportWarning)
            {
                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Error,
                    FailureCode = PortFailureCode.IncompatibleBedrockTransport,
                    ErrorMessage = transportWarning
                };
            }
            if (_agentService.State == PlayitAgentState.ReauthRequired)
            {
                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Error,
                    ErrorMessage = _agentService.LastErrorMessage ?? "The Playit credentials must be refreshed before PocketMC can resolve tunnels.",
                    IsTokenInvalid = true,
                    FailureCode = PortFailureCode.PlayitTokenInvalid
                };
            }

            if (_agentService.State == PlayitAgentState.AwaitingSetupCode)
            {
                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Error,
                    ErrorMessage = "PocketMC must be linked to Playit before tunnel resolution can continue.",
                    RequiresClaim = true,
                    FailureCode = PortFailureCode.PlayitClaimRequired
                };
            }

            if (_agentService.State != PlayitAgentState.Connected &&
                _agentService.State != PlayitAgentState.Starting)
            {
                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.AgentOffline,
                    ErrorMessage = "Playit agent is not connected.",
                    FailureCode = PortFailureCode.PlayitAgentOffline
                };
            }

            var result = await _apiClient.GetTunnelsAsync();

            if (!result.Success)
            {
                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Error,
                    ErrorMessage = result.ErrorMessage,
                    IsTokenInvalid = result.IsTokenInvalid,
                    RequiresClaim = result.RequiresClaim,
                    FailureCode = ClassifyApiFailure(result)
                };
            }

            bool isSimpleVoiceChat = IsSimpleVoiceChatRequest(request);
            if (isSimpleVoiceChat)
            {
                TunnelResolutionResult? simpleVoiceChatResult =
                    await ResolveExistingSimpleVoiceChatTunnelAsync(request, result.Tunnels);
                if (simpleVoiceChatResult != null)
                {
                    bool createCorrectVoiceTunnelAfterWarning =
                        allowAutoCreate &&
                        simpleVoiceChatResult.ErrorMessage?.Contains("points to local port", StringComparison.OrdinalIgnoreCase) == true;

                    if (simpleVoiceChatResult.Status == TunnelResolutionResult.TunnelStatus.Found ||
                        !allowAutoCreate ||
                        simpleVoiceChatResult.FailureCode != PortFailureCode.PublicReachabilityFailure ||
                        !createCorrectVoiceTunnelAfterWarning)
                    {
                        return simpleVoiceChatResult;
                    }
                }
            }

            var matching = PlayitApiClient.FindTunnelForRequest(result.Tunnels, request, _apiClient.GetAgentId());
            if (matching != null)
            {
                if (string.IsNullOrWhiteSpace(matching.PublicAddress))
                {
                    TunnelResolutionResult? polled = await PollForPublicAddressAsync(
                        request,
                        TunnelResolutionResult.TunnelStatus.Found);

                    return polled ?? new TunnelResolutionResult
                    {
                        Status = TunnelResolutionResult.TunnelStatus.LimitReached,
                        ErrorMessage = "Playit tunnel exists but no public address could be allocated (tunnel limit reached). Visit playit.gg to manage or delete unused tunnels.",
                        FailureCode = PortFailureCode.TunnelLimitReached,
                        TunnelId = matching.Id,
                        ExistingTunnels = result.Tunnels
                    };
                }

                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Found,
                    PublicAddress = matching.PublicAddress,
                    NumericAddress = matching.NumericAddress,
                    TunnelId = matching.Id,
                    ExistingTunnels = result.Tunnels
                };
            }
            if (request.UseBedrockNetherNet && BedrockTunnelCompatibility.IsBds(request))
            {
                string? agentId = _apiClient.GetAgentId();
                var owned = PlayitApiClient.FindNamedNetherNetTunnels(result.Tunnels, request);
                if (string.IsNullOrWhiteSpace(agentId) || owned.Length > 1 ||
                    (owned.Length == 1 && !PlayitApiClient.IsCompatibleNetherNetOrigin(owned[0], agentId)))
                    return NetherNetConflict("The instance's NetherNet tunnel is disabled, ambiguous or assigned to another origin. Check the Playit dashboard before retrying.");

                // Do not silently adopt an existing manual tunnel or one belonging to a
                // different agent. Other PocketMC-managed tunnels keep their own identity.
                bool unrelatedAtPort = result.Tunnels.Any(t =>
                    string.Equals(t.TunnelType, BedrockTunnelCompatibility.NetherNetTunnelType, StringComparison.OrdinalIgnoreCase) &&
                    t.Port == request.Port &&
                    (!request.InstanceId.HasValue || !PlayitApiClient.IsManagedNetherNetName(t.Name) ||
                     !PlayitApiClient.IsCompatibleNetherNetOrigin(t, agentId)));
                if (unrelatedAtPort)
                    return NetherNetConflict("A separate or disabled NetherNet tunnel already points to this port. Check the Playit dashboard before retrying.");

                if (owned.Length == 1 && request.InstanceId.HasValue)
                {
                    if (!allowAutoCreate)
                        return NetherNetConflict("This instance's NetherNet tunnel still points to its previous local port.");
                    return await RebindOwnedNetherNetAsync(request, owned[0], agentId);
                }
            }

            if (!allowAutoCreate)
            {
                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Error,
                    ErrorMessage = $"No matching Playit tunnel exists for {request.DisplayName} port {request.Port}.",
                    FailureCode = PortFailureCode.PublicReachabilityFailure,
                    ExistingTunnels = result.Tunnels
                };
            }

            // No matching tunnel exists — auto-create one via the API.
            // The API will reject the request if the account's tunnel limit is reached.
            return await AutoCreateTunnelAsync(request, result.Tunnels);
        }

        /// <summary>
        /// Automatically provisions a new PlayIt tunnel matching the given port request.
        /// On success, re-fetches tunnels to resolve the connect address.
        /// On failure, logs the error and returns a non-blocking error result.
        /// </summary>
        private async Task<TunnelResolutionResult> AutoCreateTunnelAsync(PortCheckRequest request, IReadOnlyList<TunnelData> existingTunnels)
        {
            bool isSimpleVoiceChat = IsSimpleVoiceChatRequest(request);
            if (isSimpleVoiceChat)
            {
                SimpleVoiceChatTunnelMatch existing =
                    PlayitApiClient.FindSimpleVoiceChatTunnelStatus(existingTunnels, request.Port, _apiClient.GetAgentId());

                if (existing.Status == SimpleVoiceChatTunnelMatchStatus.FoundReady && existing.Tunnel != null)
                {
                    return Found(existing.Tunnel, existingTunnels);
                }

                if (existing.Status == SimpleVoiceChatTunnelMatchStatus.FoundDisabled && existing.Tunnel != null)
                {
                    TunnelResolutionResult? enabled = await TryEnableSimpleVoiceChatTunnelAsync(existing.Tunnel, request, existingTunnels);
                    return enabled ?? BuildSimpleVoiceChatStateResult(existing, request, existingTunnels);
                }

                if (existing.Status == SimpleVoiceChatTunnelMatchStatus.FoundDisabled ||
                    existing.Status == SimpleVoiceChatTunnelMatchStatus.FoundPendingAllocation ||
                    existing.Status == SimpleVoiceChatTunnelMatchStatus.FoundDifferentAgent)
                {
                    return BuildSimpleVoiceChatStateResult(existing, request, existingTunnels);
                }
            }

            bool isBedrock = !isSimpleVoiceChat &&
                             (request.Protocol == PortProtocol.Udp ||
                             request.BindingRole is PortBindingRole.BedrockServer
                                 or PortBindingRole.PocketMineServer
                                 or PortBindingRole.GeyserBedrock ||
                             request.Engine is PortEngine.BedrockDedicated
                                 or PortEngine.PocketMine
                                 or PortEngine.Geyser);

            string tunnelType = isSimpleVoiceChat ? "mc-simple-voice-chat"
                : request.UseBedrockNetherNet && BedrockTunnelCompatibility.IsBds(request)
                    ? BedrockTunnelCompatibility.NetherNetTunnelType
                    : isBedrock ? "minecraft-bedrock" : "minecraft-java";
            string safeName = SanitizeTunnelName(request.InstanceName ?? request.DisplayName ?? "server");
            string tunnelName = isSimpleVoiceChat
                ? $"{safeName}-simple-voice-chat"
                : $"{safeName}-{tunnelType}";

            if (string.Equals(tunnelType, BedrockTunnelCompatibility.NetherNetTunnelType, StringComparison.Ordinal))
            {
                // Stable short name for reconciliation after a lost response.
                tunnelName = PlayitApiClient.NetherNetTunnelName(request);
                string? agentId = _apiClient.GetAgentId();
                if (string.IsNullOrWhiteSpace(agentId) || !_netherNetAttempts.TryAdd((agentId, tunnelName), 0))
                    return new TunnelResolutionResult
                    {
                        Status = TunnelResolutionResult.TunnelStatus.Error,
                        FailureCode = PortFailureCode.PublicReachabilityFailure,
                        ErrorMessage = "A NetherNet creation was already attempted this session. Check the Playit dashboard before retrying."
                    };
            }

            _logger.LogInformation(
                "Auto-creating Playit tunnel: Name={TunnelName}, Type={TunnelType}, Port={Port}",
                tunnelName, tunnelType, request.Port);

            TunnelCreateResult createResult = await _apiClient.CreateTunnelAsync(tunnelName, tunnelType, request.Port);

            if (!createResult.Success)
            {
                // Check if the API rejected because the tunnel limit was hit
                if (createResult.IsLimitError)
                {
                    _logger.LogInformation(
                        "Playit tunnel limit reached for port {Port}. Upgrade required.",
                        request.Port);

                    return new TunnelResolutionResult
                    {
                        Status = TunnelResolutionResult.TunnelStatus.LimitReached,
                        ErrorMessage = "Tunnel limit reached. Visit playit.gg to upgrade.",
                        FailureCode = PortFailureCode.TunnelLimitReached,
                        CreateErrorCode = createResult.ErrorCode,
                        ExistingTunnels = existingTunnels
                    };
                }

                _logger.LogWarning(
                    "Playit auto-create failed for port {Port}: {Error}",
                    request.Port, createResult.ErrorMessage);

                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Error,
                    ErrorMessage = $"Automatic tunnel creation failed: {createResult.ErrorMessage}",
                    IsTokenInvalid = createResult.IsTokenInvalid,
                    RequiresClaim = createResult.RequiresClaim,
                    CreateErrorCode = createResult.ErrorCode
                };
            }

            _logger.LogInformation(
                "Playit tunnel created (id={TunnelId}). Resolving connect address...",
                createResult.TunnelId);

            // Re-fetch tunnels to resolve the connect address.
            // Playit Anycast routing can take 5-25s to allocate dedicated edge slots.
            // We poll with progressive backoff and return immediately as soon as the address is ready.
            for (int attempt = 0; attempt < 30; attempt++)
            {
                if (attempt > 0)
                {
                    int delayMs = attempt < 3 ? 500 : 1000;
                    await Task.Delay(TimeSpan.FromMilliseconds(delayMs));
                }

                TunnelListResult refreshed = await _apiClient.GetTunnelsAsync();
                if (!refreshed.Success)
                {
                    continue;
                }

                TunnelData? created = PlayitApiClient.FindTunnelForRequest(refreshed.Tunnels, request, _apiClient.GetAgentId());

                if (created != null && !string.IsNullOrWhiteSpace(created.PublicAddress) &&
                    (!request.UseBedrockNetherNet || string.Equals(created.Id, createResult.TunnelId, StringComparison.OrdinalIgnoreCase)))
                {
                    return new TunnelResolutionResult
                    {
                        Status = TunnelResolutionResult.TunnelStatus.AutoCreated,
                        PublicAddress = created.PublicAddress,
                        NumericAddress = created.NumericAddress,
                        TunnelId = created.Id
                    };
                }
            }

            if (request.UseBedrockNetherNet)
                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.FoundPendingAllocation,
                    TunnelId = createResult.TunnelId,
                    FailureCode = PortFailureCode.PublicReachabilityFailure,
                    ErrorMessage = "NetherNet tunnel created; waiting for Playit to allocate a public address. Check the Playit dashboard."
                };

            // Tunnel was created but we couldn't resolve a public address within the timeout (allocation limit reached)
            _logger.LogWarning(
                "Tunnel was created for port {Port} but a public address could not be allocated within timeout (tunnel limit reached).",
                request.Port);

            return new TunnelResolutionResult
            {
                Status = TunnelResolutionResult.TunnelStatus.LimitReached,
                FailureCode = PortFailureCode.TunnelLimitReached,
                ErrorMessage = "Playit could not allocate a public address (tunnel limit reached). Visit playit.gg to manage your tunnels."
            };
        }

        private static TunnelResolutionResult NetherNetConflict(string message) => new()
        {
            Status = TunnelResolutionResult.TunnelStatus.Error,
            ErrorMessage = message,
            FailureCode = PortFailureCode.PublicReachabilityFailure
        };

        private async Task<TunnelResolutionResult> RebindOwnedNetherNetAsync(PortCheckRequest request, TunnelData owned, string agentId)
        {
            var attemptKey = (agentId, owned.Id, request.Port);
            if (!_netherNetRebindAttempts.TryAdd(attemptKey, 0))
                return NetherNetConflict("A NetherNet port update was already attempted. Check the Playit dashboard before retrying.");

            // Only the deterministic, enabled, same-agent instance tunnel reaches this path.
            // Do not delete/create, rename, enable a disabled tunnel, or touch other tunnels.
            TunnelActionResult action = await _apiClient.RebindNetherNetTunnelAsync(owned, request.Port);
            if (!action.Success)
            {
                // A timeout can be ambiguous. Re-list once, never resubmit blindly.
                TunnelListResult refreshed = await _apiClient.GetTunnelsAsync();
                TunnelData? resolved = refreshed.Success
                    ? PlayitApiClient.FindTunnelForRequest(refreshed.Tunnels, request, agentId) : null;
                if (resolved?.Id == owned.Id && !string.IsNullOrWhiteSpace(resolved.PublicAddress))
                {
                    _netherNetRebindAttempts.TryRemove(attemptKey, out _);
                    return Found(resolved, refreshed.Tunnels);
                }
                return NetherNetConflict("Playit could not confirm the instance's NetherNet port update. Check the tunnel's local port in the dashboard.");
            }

            TunnelResolutionResult? confirmed = await PollForPublicAddressAsync(request, TunnelResolutionResult.TunnelStatus.Found, owned.Id);
            if (confirmed != null)
            {
                _netherNetRebindAttempts.TryRemove(attemptKey, out _);
                return confirmed;
            }
            return NetherNetConflict("Playit has not confirmed the updated NetherNet address yet. Check the dashboard.");
        }

        private async Task<TunnelResolutionResult?> PollForPublicAddressAsync(
            PortCheckRequest request,
            TunnelResolutionResult.TunnelStatus successStatus,
            string? expectedId = null)
        {
            for (int attempt = 0; attempt < 30; attempt++)
            {
                int delayMs = attempt < 2 ? 500 : 1000;
                await Task.Delay(TimeSpan.FromMilliseconds(delayMs));
                TunnelListResult refreshed = await _apiClient.GetTunnelsAsync();
                if (!refreshed.Success)
                {
                    continue;
                }

                TunnelData? matching = PlayitApiClient.FindTunnelForRequest(refreshed.Tunnels, request, _apiClient.GetAgentId());
                if (matching != null && !string.IsNullOrWhiteSpace(matching.PublicAddress) &&
                    (expectedId == null || string.Equals(matching.Id, expectedId, StringComparison.OrdinalIgnoreCase)))
                {
                    return new TunnelResolutionResult
                    {
                        Status = successStatus,
                        PublicAddress = matching.PublicAddress,
                        NumericAddress = matching.NumericAddress,
                        TunnelId = matching.Id,
                        ExistingTunnels = refreshed.Tunnels
                    };
                }
            }

            return null;
        }

        private async Task<TunnelResolutionResult?> ResolveExistingSimpleVoiceChatTunnelAsync(
            PortCheckRequest request,
            IReadOnlyList<TunnelData> tunnels)
        {
            SimpleVoiceChatTunnelMatch match =
                PlayitApiClient.FindSimpleVoiceChatTunnelStatus(tunnels, request.Port, _apiClient.GetAgentId());

            if (match.Status == SimpleVoiceChatTunnelMatchStatus.FoundReady && match.Tunnel != null)
            {
                return Found(match.Tunnel, tunnels);
            }

            if (match.Status == SimpleVoiceChatTunnelMatchStatus.FoundPendingAllocation)
            {
                TunnelResolutionResult? polled = await PollPendingSimpleVoiceChatAllocationAsync(request);
                return polled ?? BuildSimpleVoiceChatStateResult(match, request, tunnels);
            }

            if (match.Status == SimpleVoiceChatTunnelMatchStatus.Missing)
            {
                return null;
            }

            return BuildSimpleVoiceChatStateResult(match, request, tunnels);
        }

        private async Task<TunnelResolutionResult?> PollPendingSimpleVoiceChatAllocationAsync(PortCheckRequest request)
        {
            for (int attempt = 0; attempt < 30; attempt++)
            {
                int delayMs = attempt < 2 ? 500 : 1000;
                await Task.Delay(TimeSpan.FromMilliseconds(delayMs));
                TunnelListResult refreshed = await _apiClient.GetTunnelsAsync();
                if (!refreshed.Success)
                {
                    continue;
                }

                SimpleVoiceChatTunnelMatch match =
                    PlayitApiClient.FindSimpleVoiceChatTunnelStatus(refreshed.Tunnels, request.Port, _apiClient.GetAgentId());
                if (match.Status == SimpleVoiceChatTunnelMatchStatus.FoundReady && match.Tunnel != null)
                {
                    return Found(match.Tunnel, refreshed.Tunnels);
                }

                if (match.Status != SimpleVoiceChatTunnelMatchStatus.FoundPendingAllocation)
                {
                    return BuildSimpleVoiceChatStateResult(match, request, refreshed.Tunnels);
                }
            }

            return null;
        }

        private static TunnelResolutionResult Found(TunnelData tunnel, IReadOnlyList<TunnelData> existingTunnels)
        {
            return new TunnelResolutionResult
            {
                Status = TunnelResolutionResult.TunnelStatus.Found,
                PublicAddress = tunnel.PublicAddress,
                NumericAddress = tunnel.NumericAddress,
                TunnelId = tunnel.Id,
                ExistingTunnels = existingTunnels
            };
        }

        private static TunnelResolutionResult BuildSimpleVoiceChatStateResult(
            SimpleVoiceChatTunnelMatch match,
            PortCheckRequest request,
            IReadOnlyList<TunnelData> existingTunnels)
        {
            string message = match.Status switch
            {
                SimpleVoiceChatTunnelMatchStatus.FoundDisabled =>
                    $"A Simple Voice Chat Playit tunnel exists for port {request.Port}, but it is disabled.",
                SimpleVoiceChatTunnelMatchStatus.FoundPendingAllocation =>
                    $"A Simple Voice Chat Playit tunnel exists for port {request.Port}, but its public address is still pending.",
                SimpleVoiceChatTunnelMatchStatus.FoundWrongPort =>
                    $"A Simple Voice Chat Playit tunnel exists, but it points to local port {match.Tunnel?.Port} instead of {request.Port}.",
                SimpleVoiceChatTunnelMatchStatus.FoundDifferentAgent =>
                    "A Simple Voice Chat Playit tunnel exists for this port, but it belongs to a different Playit agent.",
                SimpleVoiceChatTunnelMatchStatus.Missing =>
                    $"No Simple Voice Chat Playit tunnel exists for port {request.Port}.",
                _ => $"Simple Voice Chat tunnel is not ready for port {request.Port}."
            };

            return new TunnelResolutionResult
            {
                Status = TunnelResolutionResult.TunnelStatus.Error,
                ErrorMessage = message,
                FailureCode = PortFailureCode.PublicReachabilityFailure,
                ExistingTunnels = existingTunnels
            };
        }

        private async Task<TunnelResolutionResult?> TryEnableSimpleVoiceChatTunnelAsync(
            TunnelData tunnel,
            PortCheckRequest request,
            IReadOnlyList<TunnelData> existingTunnels)
        {
            if (string.IsNullOrWhiteSpace(tunnel.Id))
            {
                return null;
            }

            TunnelActionResult enableResult = await _apiClient.EnableTunnelAsync(tunnel.Id, enabled: true);
            if (!enableResult.Success)
            {
                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Error,
                    ErrorMessage = $"A disabled Simple Voice Chat tunnel exists, but PocketMC could not enable it: {enableResult.ErrorMessage}",
                    FailureCode = PortFailureCode.PublicReachabilityFailure,
                    ExistingTunnels = existingTunnels
                };
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                TunnelListResult refreshed = await _apiClient.GetTunnelsAsync();
                if (!refreshed.Success)
                {
                    continue;
                }

                SimpleVoiceChatTunnelMatch match =
                    PlayitApiClient.FindSimpleVoiceChatTunnelStatus(refreshed.Tunnels, request.Port, _apiClient.GetAgentId());
                if (match.Status == SimpleVoiceChatTunnelMatchStatus.FoundReady && match.Tunnel != null)
                {
                    return Found(match.Tunnel, refreshed.Tunnels);
                }

                if (match.Status == SimpleVoiceChatTunnelMatchStatus.FoundPendingAllocation)
                {
                    TunnelResolutionResult? polled = await PollPendingSimpleVoiceChatAllocationAsync(request);
                    return polled ?? BuildSimpleVoiceChatStateResult(match, request, refreshed.Tunnels);
                }
            }

            return null;
        }

        /// <summary>
        /// Sanitizes an instance name for use as a PlayIt tunnel name.
        /// Keeps only ASCII alphanumeric characters and hyphens.
        /// </summary>
        private static string SanitizeTunnelName(string name)
        {
            char[] sanitized = name
                .ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '-')
                .ToArray();
            string result = new string(sanitized).Trim('-');
            return string.IsNullOrWhiteSpace(result) ? "pocketmc-server" : result;
        }

        /// <summary>
        /// Polls the API every 5 seconds until a tunnel for the given port appears.
        /// Returns the public address when found, or null on timeout/cancellation.
        /// </summary>
        public async Task<string?> PollForNewTunnelAsync(int serverPort, CancellationToken cancellationToken, TimeSpan? timeout = null)
        {
            return await PollForNewTunnelAsync(new PortCheckRequest(serverPort), cancellationToken, timeout);
        }

        public async Task<string?> PollForNewTunnelAsync(PortCheckRequest request, CancellationToken cancellationToken, TimeSpan? timeout = null)
        {
            TunnelResolutionResult result = await PollForNewTunnelResultAsync(request, cancellationToken, timeout);
            return result.Status == TunnelResolutionResult.TunnelStatus.Found
                ? result.PublicAddress
                : null;
        }

        public async Task<TunnelResolutionResult> PollForNewTunnelResultAsync(PortCheckRequest request, CancellationToken cancellationToken, TimeSpan? timeout = null)
        {
            if (BedrockTunnelCompatibility.GetTunnelWarning(request) is string transportWarning)
            {
                return new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Error,
                    FailureCode = PortFailureCode.IncompatibleBedrockTransport,
                    ErrorMessage = transportWarning
                };
            }
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromMinutes(5));
            TunnelResolutionResult? lastFailure = null;

            while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(5000, cancellationToken);

                var result = await _apiClient.GetTunnelsAsync();
                if (result.Success)
                {
                    var matching = PlayitApiClient.FindTunnelForRequest(result.Tunnels, request, _apiClient.GetAgentId());
                    if (matching != null && !string.IsNullOrWhiteSpace(matching.PublicAddress))
                    {
                        return new TunnelResolutionResult
                        {
                            Status = TunnelResolutionResult.TunnelStatus.Found,
                            PublicAddress = matching.PublicAddress,
                            NumericAddress = matching.NumericAddress,
                            TunnelId = matching.Id
                        };
                    }

                    if (matching != null)
                    {
                        lastFailure = new TunnelResolutionResult
                        {
                            Status = TunnelResolutionResult.TunnelStatus.FoundPendingAllocation,
                            FailureCode = PortFailureCode.PublicReachabilityFailure,
                            ErrorMessage = "Playit tunnel found, waiting for public address allocation.",
                            TunnelId = matching.Id
                        };
                    }

                    continue;
                }

                lastFailure = new TunnelResolutionResult
                {
                    Status = TunnelResolutionResult.TunnelStatus.Error,
                    ErrorMessage = result.ErrorMessage,
                    IsTokenInvalid = result.IsTokenInvalid,
                    RequiresClaim = result.RequiresClaim,
                    FailureCode = ClassifyApiFailure(result)
                };
            }

            return lastFailure ?? new TunnelResolutionResult
            {
                Status = TunnelResolutionResult.TunnelStatus.Error,
                FailureCode = PortFailureCode.PublicReachabilityFailure,
                ErrorMessage = $"Timed out waiting for a Playit public address for {request.DisplayName} port {request.Port}."
            };
        }

        private static PortFailureCode ClassifyApiFailure(TunnelListResult result)
        {
            if (result.IsTokenInvalid)
            {
                return PortFailureCode.PlayitTokenInvalid;
            }

            if (result.RequiresClaim)
            {
                return PortFailureCode.PlayitClaimRequired;
            }

            return PortFailureCode.PublicReachabilityFailure;
        }

        private static bool IsSimpleVoiceChatRequest(PortCheckRequest request)
        {
            return request.BindingRole == PortBindingRole.SimpleVoiceChat ||
                   request.Engine == PortEngine.SimpleVoiceChat;
        }
    }
}
