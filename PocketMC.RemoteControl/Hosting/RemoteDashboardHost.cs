using PocketMC.RemoteControl.Models;
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Interfaces.Instances;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Mods;
using PocketMC.Domain.Models;
using PocketMC.RemoteControl.Services;
using PocketMC.RemoteControl.Tunnels;
using PocketMC.Application.Services.Shell;
using PocketMC.Domain.Security;
using System.Security.Claims;

namespace PocketMC.RemoteControl.Hosting;

public sealed class RemoteDashboardHost
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ApplicationState _applicationState;
    private readonly RemoteStatusService _statusService;
    private readonly RemoteInstanceControlService _instanceControlService;
    private readonly RemotePlayerActionService _playerActionService;
    private readonly RemoteConsoleWebSocketHandler _webSocketHandler;
    private readonly RemoteAuditLogService _auditLogService;
    private readonly RemoteRequestLimiter _requestLimiter;
    private readonly IServerLifecycleService _lifecycleService;
    private readonly RemoteTunnelManager _tunnelManager;
    private readonly LocalNetworkAddressService _localNetworkAddressService;
    private readonly RemoteAuthenticationService _authenticationService;
    private readonly ILogger<RemoteDashboardHost> _logger;
    private readonly InstanceRegistry? _instanceRegistry;
    private readonly ServerConfigurationService? _serverConfigurationService;
    private readonly PocketMC.Infrastructure.Backups.BackupService? _backupService;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> _activeBackups = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ChunkUploadState> _activeChunkUploads = new();
    private readonly SemaphoreSlim _startGate = new(1, 1);

    private sealed class ChunkUploadState
    {
        public string StagedPath { get; init; } = string.Empty;
        public string DestinationPath { get; init; } = string.Empty;
        public int NextChunkIndex { get; set; }
        public long TotalBytesWritten { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }
    }
    private WebApplication? _app;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _revokedSessions = new();
    private readonly InstanceOperationCoordinator _operations = new();

    public RemoteDashboardHost(
        ApplicationState applicationState,
        RemoteStatusService statusService,
        RemoteInstanceControlService instanceControlService,
        RemotePlayerActionService playerActionService,
        RemoteConsoleWebSocketHandler webSocketHandler,
        RemoteAuditLogService auditLogService,
        RemoteRequestLimiter requestLimiter,
        IServerLifecycleService lifecycleService,
        RemoteTunnelManager tunnelManager,
        LocalNetworkAddressService localNetworkAddressService,
        RemoteAuthenticationService authenticationService,
        ILogger<RemoteDashboardHost> logger,
        InstanceRegistry? instanceRegistry = null,
        ServerConfigurationService? serverConfigurationService = null,
        PocketMC.Infrastructure.Backups.BackupService? backupService = null)
    {
        _applicationState = applicationState;
        _statusService = statusService;
        _instanceControlService = instanceControlService;
        _playerActionService = playerActionService;
        _webSocketHandler = webSocketHandler;
        _auditLogService = auditLogService;
        _requestLimiter = requestLimiter;
        _lifecycleService = lifecycleService;
        _tunnelManager = tunnelManager;
        _localNetworkAddressService = localNetworkAddressService;
        _authenticationService = authenticationService;
        _logger = logger;
        _instanceRegistry = instanceRegistry;
        _serverConfigurationService = serverConfigurationService;
        _backupService = backupService;
    }

    public bool IsRunning => _app != null;

    // Observe the actual bound endpoint after startup, including an OS-assigned test port.
    internal int BoundPort => _app?.Urls.Select(url => new Uri(url).Port).Single()
        ?? throw new InvalidOperationException("Remote Control host is not running.");

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            if (_app != null || !_applicationState.Settings.RemoteControl.Enabled)
            {
                return;
            }

            RemoteControlSettings settings = _applicationState.Settings.RemoteControl;
            bool lanOnly = settings.AccessMode == RemoteAccessMode.LanOnly || !settings.RequireAuthentication;
            string bindAddress = lanOnly ? "0.0.0.0" : "127.0.0.1";

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(RemoteDashboardHost).Assembly.GetName().Name
            });
            builder.WebHost.UseUrls($"http://{bindAddress}:{settings.Port}");
            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                kestrel.Limits.MaxRequestBodySize = 524_288_000; // 500 MB (PlayIt HTTPS / LAN; Cloudflare chunks at <= 16 MB)
                kestrel.Limits.MinRequestBodyDataRate = null; // Avoid dropping slow uploads over remote tunnels
            });
            builder.Logging.ClearProviders();
            builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
            {
                options.MultipartBodyLengthLimit = 524_288_000; // 500 MB
            });
            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            });

            builder.Services.AddAuthentication("RemoteCookies")
                .AddCookie("RemoteCookies", options =>
                {
                    options.Cookie.Name = "PocketMCRemoteAuth";
                    options.Cookie.HttpOnly = true;
                    options.Cookie.SecurePolicy = lanOnly ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                    options.Cookie.SameSite = SameSiteMode.Strict;
                    options.ExpireTimeSpan = TimeSpan.FromHours(24);
                    options.Events.OnRedirectToLogin = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return Task.CompletedTask;
                    };
                    options.Events.OnValidatePrincipal = context =>
                    {
                        if (!IsSessionValid(context.Principal)) context.RejectPrincipal();
                        return Task.CompletedTask;
                    };
                });
            builder.Services.AddAuthorization();

            WebApplication app = builder.Build();
            app.UseWebSockets();
            app.UseAuthentication();
            app.UseAuthorization();

            app.Use(async (context, next) =>
            {
                // Simple middleware to protect WebSockets
                if (context.Request.Path.StartsWithSegments("/ws") && _applicationState.Settings.RemoteControl.RequireAuthentication)
                {
                    if (!context.User.Identity?.IsAuthenticated ?? true)
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    }
                }
                await next(context);
            });

            MapStaticFiles(app);
            MapEndpoints(app);

            await app.StartAsync(cancellationToken);
            _app = app;
            _logger.LogInformation("Remote Control host started on {BindAddress}:{Port}.", bindAddress, settings.Port);
        }
        finally
        {
            _startGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            WebApplication? app = _app;
            _app = null;
            if (app == null)
            {
                return;
            }

            await app.StopAsync(cancellationToken);
            await app.DisposeAsync();
            _logger.LogInformation("Remote Control host stopped.");
        }
        finally
        {
            _startGate.Release();
        }
    }

    private void MapStaticFiles(WebApplication app)
    {
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new EmbeddedFileProvider(typeof(RemoteDashboardHost).Assembly, "PocketMC.RemoteControl.Web"),
            RequestPath = "/remote",
            ContentTypeProvider = new FileExtensionContentTypeProvider(),
            OnPrepareResponse = ctx =>
            {
                var path = ctx.Context.Request.Path.Value ?? "";
                if (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/", StringComparison.OrdinalIgnoreCase))
                {
                    // Require revalidation for HTML entry points so changes are picked up immediately
                    ctx.Context.Response.Headers["Cache-Control"] = "no-cache";
                }
                else
                {
                    // Cache other static assets (JS, CSS, images) for up to 1 day, easily bypassed via browser force-reload
                    ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=86400";
                }
            }
        });

        app.MapGet("/", () => Results.Redirect("/remote/index.html"));
        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
    }

    private void MapEndpoints(WebApplication app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter(async (context, next) =>
        {
            var path = context.HttpContext.Request.Path.Value;
            if (path == "/api/login" || path == "/api/status")
            {
                return await next(context);
            }

            if (_applicationState.Settings.RemoteControl.RequireAuthentication)
            {
                if (!context.HttpContext.User.Identity?.IsAuthenticated ?? true)
                {
                    return Results.Unauthorized();
                }
            }
            try { return await next(context); }
            catch (JsonException) { return Results.BadRequest(new { error = "Invalid JSON payload." }); }
            catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (ArgumentException) { return Results.BadRequest(new { error = "Invalid request value." }); }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        });

        api.MapPost("/login", async (HttpContext context) =>
        {
            foreach (var expired in _revokedSessions.Where(p => p.Value < DateTimeOffset.UtcNow)) _revokedSessions.TryRemove(expired.Key, out _);
            var clientIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            if (!_requestLimiter.TryConsume("login:remote", clientIp, 5, TimeSpan.FromMinutes(1)))
            {
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }

            var request = await ReadJsonAsync<RemoteLoginRequest>(context);
            var settings = _applicationState.Settings.RemoteControl;

            if (settings.RequireAuthentication)
            {
                if (request == null || string.IsNullOrWhiteSpace(request.Password))
                {
                    return Results.BadRequest(new { error = "Password is required" });
                }

                if (string.IsNullOrWhiteSpace(request.Username))
                {
                    return Results.BadRequest(new { error = "Username is required" });
                }

                bool isAdmin = string.Equals(request.Username.Trim(), settings.Username?.Trim(), StringComparison.OrdinalIgnoreCase);
                bool valid = false;
                string? credentialHash = settings.PasswordHash;
                string? credentialName = settings.Username;
                string role = "User";
                string userId = "Admin";

                if (isAdmin)
                {
                    valid = _authenticationService.VerifyPassword(request.Password, settings.PasswordHash);
                    if (valid)
                    {
                        role = "Admin";
                        userId = "Admin";
                    }
                }
                else
                {
                    var subUser = settings.Users?.FirstOrDefault(u => string.Equals(u.Username?.Trim(), request.Username.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (subUser != null)
                    {
                        valid = _authenticationService.VerifyPassword(request.Password, subUser.PasswordHash);
                        if (valid)
                        {
                            role = "User";
                            userId = subUser.Id;
                            credentialHash = subUser.PasswordHash;
                            credentialName = subUser.Username;
                        }
                    }
                }

                if (!valid)
                {
                    return Results.BadRequest(new { error = "Invalid credentials" });
                }

                var claims = new List<Claim>
                {
                    new Claim(ClaimTypes.Name, request.Username.Trim()),
                    new Claim(ClaimTypes.Role, role),
                    new Claim("UserId", userId),
                    new Claim("SecurityStamp", settings.SecurityStamp),
                    new Claim("CredentialVersion", RemoteAuthenticationService.CredentialVersion(credentialHash, credentialName)),
                    new Claim("SessionId", Guid.NewGuid().ToString("N"))
                };
                var claimsIdentity = new ClaimsIdentity(claims, "RemoteCookies");
                var authProperties = new AuthenticationProperties
                {
                    IsPersistent = true,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddHours(24)
                };

                await context.SignInAsync("RemoteCookies", new ClaimsPrincipal(claimsIdentity), authProperties);
            }
            else
            {
                var claims = new List<Claim>
                {
                    new Claim(ClaimTypes.Name, "Admin"),
                    new Claim(ClaimTypes.Role, "Admin"),
                    new Claim("UserId", "Admin"),
                    new Claim("SecurityStamp", settings.SecurityStamp),
                    new Claim("CredentialVersion", RemoteAuthenticationService.CredentialVersion(settings.PasswordHash, settings.Username)),
                    new Claim("SessionId", Guid.NewGuid().ToString("N"))
                };
                var claimsIdentity = new ClaimsIdentity(claims, "RemoteCookies");
                var authProperties = new AuthenticationProperties
                {
                    IsPersistent = true,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddHours(24)
                };

                await context.SignInAsync("RemoteCookies", new ClaimsPrincipal(claimsIdentity), authProperties);
            }

            return Results.Ok(new { success = true });
        });

        api.MapPost("/logout", async (HttpContext context) =>
        {
            string? id = context.User.FindFirstValue("SessionId");
            if (id != null) _revokedSessions[id] = DateTimeOffset.UtcNow.AddHours(24);
            await context.SignOutAsync("RemoteCookies");
            return Results.Ok(new { success = true });
        });

        api.MapGet("/status", (HttpContext context) => Results.Ok(BuildDashboardStatus(context)));

        api.MapGet("/instances", (HttpContext context) =>
        {
            var allInstances = _statusService.GetInstances();
            if (!_applicationState.Settings.RemoteControl.RequireAuthentication || IsAdmin(context))
            {
                return Results.Ok(allInstances);
            }

            var permitted = allInstances.Where(i => HasInstanceAccess(context, i.Id)).ToList();
            return Results.Ok(permitted);
        });

        api.MapGet("/instances/{instanceId:guid}/status", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            RemoteInstanceStatusDto? status = await _statusService.GetInstanceStatusAsync(instanceId);
            return status == null ? Results.NotFound() : Results.Ok(status);
        });

        api.MapPost("/instances/{instanceId:guid}/start", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var result = await _instanceControlService.StartAsync(instanceId);
            _auditLogService.Log(context.User.Identity?.Name, "instance.start", instanceId, null, result.Success, result.Success ? null : result.Message);
            return ToActionResult(result);
        });

        api.MapPost("/instances/{instanceId:guid}/stop", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var result = await _instanceControlService.StopAsync(instanceId);
            _auditLogService.Log(context.User.Identity?.Name, "instance.stop", instanceId, null, result.Success, result.Success ? null : result.Message);
            return ToActionResult(result);
        });

        api.MapPost("/instances/{instanceId:guid}/restart", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var result = await _instanceControlService.RestartAsync(instanceId);
            _auditLogService.Log(context.User.Identity?.Name, "instance.restart", instanceId, null, result.Success, result.Success ? null : result.Message);
            return ToActionResult(result);
        });

        api.MapGet("/instances/{instanceId:guid}/console/history", (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteConsoleCommands))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var process = _lifecycleService.GetProcess(instanceId);
            return process == null
                ? Results.NotFound()
                : Results.Ok(process.OutputBuffer.ToArray());
        });

        api.MapPost("/instances/{instanceId:guid}/console/command", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteConsoleCommands))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!_requestLimiter.TryConsume("console:remote", instanceId.ToString("D"), 30, TimeSpan.FromMinutes(1)))
            {
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }

            RemoteCommandRequest? request = await ReadJsonAsync<RemoteCommandRequest>(context);
            if (string.IsNullOrWhiteSpace(request?.Command))
            {
                return Results.BadRequest(new { error = "Command is required." });
            }

            var process = _lifecycleService.GetProcess(instanceId);
            if (process == null || !_lifecycleService.IsRunning(instanceId))
            {
                return Results.NotFound();
            }

            await process.WriteInputAsync(request.Command.Trim());

            _auditLogService.Log(context.User.Identity?.Name, "console.command", instanceId);
            return Results.Ok(new { sent = true });
        });


        api.MapGet("/instances/{instanceId:guid}/players", (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var process = _lifecycleService.GetProcess(instanceId);
            return process == null
                ? Results.NotFound()
                : Results.Ok(new
                {
                    players = process.OnlinePlayerNames,
                    playerCount = process.PlayerCount
                });
        });


        foreach (string action in new[] { "kick", "ban", "pardon", "op", "deop" })
        {
            api.MapPost($"/instances/{{instanceId:guid}}/players/{{name}}/{action}", async (HttpContext context, Guid instanceId, string name) =>
            {
                if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemotePlayerActions))
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }

                RemotePlayerActionRequest? request = await ReadJsonAsync<RemotePlayerActionRequest>(context);
                RemoteControlActionResult result = await _playerActionService.ExecuteAsync(instanceId, name, action, request, context.User.Identity?.Name);
                return ToActionResult(result);
            });
        }

        api.MapGet("/instances/{instanceId:guid}/properties", (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteServerSettings))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var metadata = _instanceRegistry?.GetById(instanceId);
            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (metadata == null || string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir))
            {
                return Results.NotFound();
            }

            var config = _serverConfigurationService?.Load(metadata, serverDir);
            if (config == null)
            {
                return Results.NotFound();
            }

            var dto = new RemoteServerPropertiesDto
            {
                Motd = config.Motd ?? string.Empty,
                Gamemode = config.Gamemode ?? "survival",
                Difficulty = config.Difficulty ?? "easy",
                MaxPlayers = int.TryParse(config.MaxPlayers, out int mp) ? mp : 20,
                Pvp = config.Pvp,
                Whitelist = config.WhiteList,
                AllowFlight = config.AllowFlight,
                AllowCommandBlock = config.AllowCommandBlock,
                AllowNether = config.AllowNether,
                ViewDistance = config.ViewDistance ?? "10",
                Seed = config.Seed ?? string.Empty
            };

            return Results.Ok(dto);
        });

        api.MapPut("/instances/{instanceId:guid}/properties", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteServerSettings))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var metadata = _instanceRegistry?.GetById(instanceId);
            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (metadata == null || string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir))
            {
                return Results.NotFound();
            }

            var request = await ReadJsonAsync<RemoteServerPropertiesDto>(context);
            if (request == null || !request.IsValid())
            {
                return Results.BadRequest(new { error = "Invalid properties payload or unsupported values." });
            }

            var config = _serverConfigurationService?.Load(metadata, serverDir) ?? new ServerConfiguration();
            config.Motd = request.Motd ?? config.Motd;
            config.Gamemode = request.Gamemode ?? config.Gamemode;
            config.Difficulty = request.Difficulty ?? config.Difficulty;
            config.MaxPlayers = request.MaxPlayers > 0 ? request.MaxPlayers.ToString() : config.MaxPlayers;
            config.Pvp = request.Pvp;
            config.WhiteList = request.Whitelist;
            config.AllowFlight = request.AllowFlight;
            config.AllowCommandBlock = request.AllowCommandBlock;
            config.AllowNether = request.AllowNether;
            if (!string.IsNullOrWhiteSpace(request.ViewDistance)) config.ViewDistance = request.ViewDistance;
            if (!string.IsNullOrWhiteSpace(request.Seed)) config.Seed = request.Seed;

            using var operation = await _operations.AcquireAsync(serverDir, cancellationToken: context.RequestAborted);
            _serverConfigurationService?.Save(metadata, serverDir, config);
            _auditLogService.Log(context.User.Identity?.Name, "instance.properties_update", instanceId);

            return Results.Ok(new { success = true });
        });

        api.MapGet("/instances/{instanceId:guid}/addons", (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteServerAddons))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir))
            {
                return Results.NotFound();
            }

            var addons = GetInstalledAddonsForInstance(serverDir);
            return Results.Ok(addons);
        });

        api.MapPost("/instances/{instanceId:guid}/addons/uninstall", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteServerAddons))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir))
            {
                return Results.NotFound();
            }

            var request = await ReadJsonAsync<RemoteUninstallAddonRequest>(context);
            if (string.IsNullOrWhiteSpace(request?.AddonPathOrId))
            {
                return Results.BadRequest(new { error = "Addon path is required." });
            }

            string? targetPath = ResolveInstalledAddon(serverDir, request.AddonPathOrId);

            if (targetPath == null)
            {
                return Results.BadRequest(new { error = "Path is outside instance folder." });
            }

            using var operation = await _operations.AcquireAsync(serverDir, requiresStopped: true, cancellationToken: context.RequestAborted);
            if (_lifecycleService.IsRunning(instanceId)) return Results.Conflict(new { error = "Stop the server before removing add-ons." });
            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
                _auditLogService.Log(context.User.Identity?.Name, "addon.uninstall", instanceId, request.AddonPathOrId);
                return Results.Ok(new { success = true });
            }
            else if (Directory.Exists(targetPath))
            {
                Directory.Delete(targetPath, recursive: true);
                _auditLogService.Log(context.User.Identity?.Name, "addon.uninstall", instanceId, request.AddonPathOrId);
                return Results.Ok(new { success = true });
            }

            return Results.NotFound(new { error = "Addon target not found." });
        });

        // ---------------------------------------------------------
        // File Manager Endpoints
        // ---------------------------------------------------------
        api.MapGet("/instances/{instanceId:guid}/files", (HttpContext context, Guid instanceId, string? path) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteFileManager))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir)) return Results.NotFound(new { error = "Instance folder not found" });

            string? targetPath = GetSanitizedPath(serverDir, path ?? string.Empty);
            if (targetPath == null || (!Directory.Exists(targetPath) && !File.Exists(targetPath)))
            {
                return Results.BadRequest(new { error = "Invalid directory or file path." });
            }

            if (File.Exists(targetPath))
            {
                var fi = new FileInfo(targetPath);
                return Results.Ok(new List<RemoteFileItemDto>
                {
                    new RemoteFileItemDto
                    {
                        Name = fi.Name,
                        RelativePath = Path.GetRelativePath(serverDir, fi.FullName).Replace('\\', '/'),
                        IsDirectory = false,
                        SizeBytes = fi.Length,
                        LastModified = fi.LastWriteTimeUtc,
                        Extension = fi.Extension.ToLowerInvariant()
                    }
                });
            }

            var items = new List<RemoteFileItemDto>();
            var dirInfo = new DirectoryInfo(targetPath);

            foreach (var dir in dirInfo.GetDirectories())
            {
                if (dir.Name.StartsWith(".") && dir.Name != ".pocket-mc.json") continue;
                items.Add(new RemoteFileItemDto
                {
                    Name = dir.Name,
                    RelativePath = Path.GetRelativePath(serverDir, dir.FullName).Replace('\\', '/'),
                    IsDirectory = true,
                    SizeBytes = 0,
                    LastModified = dir.LastWriteTimeUtc,
                    Extension = string.Empty
                });
            }

            foreach (var file in dirInfo.GetFiles())
            {
                items.Add(new RemoteFileItemDto
                {
                    Name = file.Name,
                    RelativePath = Path.GetRelativePath(serverDir, file.FullName).Replace('\\', '/'),
                    IsDirectory = false,
                    SizeBytes = file.Length,
                    LastModified = file.LastWriteTimeUtc,
                    Extension = file.Extension.ToLowerInvariant()
                });
            }

            return Results.Ok(items.OrderByDescending(i => i.IsDirectory).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase));
        });

        api.MapGet("/instances/{instanceId:guid}/files/content", (HttpContext context, Guid instanceId, string? path) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteFileManager))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir)) return Results.NotFound(new { error = "Instance folder not found" });

            string? targetPath = GetSanitizedPath(serverDir, path ?? string.Empty);
            if (targetPath == null || !File.Exists(targetPath)) return Results.BadRequest(new { error = "File not found." });

            var fi = new FileInfo(targetPath);
            if (fi.Length > 1 * 1024 * 1024)
            {
                return Results.Ok(new RemoteFileContentDto
                {
                    RelativePath = Path.GetRelativePath(serverDir, fi.FullName).Replace('\\', '/'),
                    Content = "[File exceeds 1 MB limit for browser editing]",
                    IsText = true,
                    IsTruncated = true,
                    SizeBytes = fi.Length
                });
            }

            string ext = fi.Extension.ToLowerInvariant();
            var binaryExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                ".jar", ".zip", ".tar", ".gz", ".7z", ".rar",
                ".png", ".jpg", ".jpeg", ".gif", ".ico",
                ".dat", ".dat_old", ".mca", ".nbt", ".lock",
                ".exe", ".dll", ".so", ".dylib", ".bin", ".db", ".sqlite", ".phar"
            };
            if (binaryExts.Contains(ext))
            {
                return Results.Ok(new RemoteFileContentDto
                {
                    RelativePath = Path.GetRelativePath(serverDir, fi.FullName).Replace('\\', '/'),
                    Content = "[Binary file cannot be viewed in text editor]",
                    IsText = false,
                    SizeBytes = fi.Length
                });
            }

            string text = File.ReadAllText(targetPath);
            return Results.Ok(new RemoteFileContentDto
            {
                RelativePath = Path.GetRelativePath(serverDir, fi.FullName).Replace('\\', '/'),
                Content = text,
                IsText = true,
                SizeBytes = fi.Length
            });
        });

        api.MapPut("/instances/{instanceId:guid}/files/content", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteFileManager))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir)) return Results.NotFound(new { error = "Instance folder not found" });

            var req = await ReadJsonAsync<SaveRemoteFileContentRequest>(context);
            if (req == null || string.IsNullOrWhiteSpace(req.RelativePath) || req.Content?.Length > 1_048_576) return Results.BadRequest(new { error = "RelativePath is required." });

            string? targetPath = GetSanitizedPath(serverDir, req.RelativePath);
            if (targetPath == null) return Results.BadRequest(new { error = "Invalid file path." });

            if (!CanModifyProtectedFile(context, targetPath, serverDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            using var operation = await _operations.AcquireAsync(serverDir, cancellationToken: context.RequestAborted);
            await PocketMC.Domain.Storage.FileUtils.AtomicWriteAllTextAsync(targetPath, req.Content ?? string.Empty, cancellationToken: context.RequestAborted);
            _auditLogService.Log(context.User.Identity?.Name, "file.save", instanceId, req.RelativePath);
            return Results.Ok(new { success = true });
        });

        api.MapDelete("/instances/{instanceId:guid}/files", (HttpContext context, Guid instanceId, string? path) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteFileManager))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir)) return Results.NotFound(new { error = "Instance folder not found" });

            if (string.IsNullOrWhiteSpace(path)) return Results.BadRequest(new { error = "Path is required." });

            string? targetPath = GetSanitizedPath(serverDir, path);
            if (targetPath == null || string.Equals(targetPath, Path.GetFullPath(serverDir), StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new { error = "Cannot delete root instance folder." });
            }

            if (!CanModifyProtectedFile(context, targetPath, serverDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
                _auditLogService.Log(context.User.Identity?.Name, "file.delete", instanceId, path);
                return Results.Ok(new { success = true });
            }
            else if (Directory.Exists(targetPath))
            {
                Directory.Delete(targetPath, recursive: true);
                _auditLogService.Log(context.User.Identity?.Name, "file.delete_dir", instanceId, path);
                return Results.Ok(new { success = true });
            }

            return Results.NotFound(new { error = "File or folder not found." });
        });

        api.MapPost("/instances/{instanceId:guid}/files/upload", async (HttpContext context, Guid instanceId, string? path) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteFileManager))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir)) return Results.NotFound(new { error = "Instance folder not found" });

            if (!context.Request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Form-data with files is required." });
            }

            var form = await context.Request.ReadFormAsync();
            string targetFolderRel = form.TryGetValue("path", out var formPath) ? formPath.ToString() : (path ?? string.Empty);

            string? targetDirectory = GetSanitizedPath(serverDir, targetFolderRel);
            if (targetDirectory == null)
            {
                return Results.BadRequest(new { error = "Invalid upload directory path." });
            }

            if (!Directory.Exists(targetDirectory))
            {
                Directory.CreateDirectory(targetDirectory);
            }

            int uploadedCount = 0;
            foreach (var file in form.Files)
            {
                if (file.Length < 0) continue;
                string fileName = Path.GetFileName(file.FileName);
                if (string.IsNullOrWhiteSpace(fileName)) continue;

                string? destinationPath = GetSanitizedPath(serverDir, Path.Combine(targetFolderRel, fileName));
                if (destinationPath == null) continue;

                if (!CanModifyProtectedFile(context, destinationPath, serverDir))
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }

                using var operation = await _operations.AcquireAsync(serverDir, cancellationToken: context.RequestAborted);
                string staged = destinationPath + $".{Guid.NewGuid():N}.upload";
                try
                {
                    await using (var targetStream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        await file.CopyToAsync(targetStream, context.RequestAborted);
                    PocketMC.Domain.Storage.FileUtils.PromoteFile(staged, destinationPath);
                }
                finally { if (File.Exists(staged)) File.Delete(staged); }
                uploadedCount++;
                _auditLogService.Log(context.User.Identity?.Name, "file.upload", instanceId, Path.GetRelativePath(serverDir, destinationPath));
            }

            if (uploadedCount == 0)
            {
                return Results.BadRequest(new { error = "No valid files were included in the upload." });
            }

            return Results.Ok(new { success = true, uploaded = uploadedCount });
        });

        api.MapPost("/instances/{instanceId:guid}/files/upload/chunk", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteFileManager))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            if (string.IsNullOrEmpty(serverDir) || !Directory.Exists(serverDir)) return Results.NotFound(new { error = "Instance folder not found" });

            if (!context.Request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Form-data with upload chunk is required." });
            }

            var form = await context.Request.ReadFormAsync();
            string targetFolderRel = form.TryGetValue("path", out var formPath) ? formPath.ToString() : string.Empty;
            string rawFileName = form.TryGetValue("fileName", out var formFileName) ? formFileName.ToString() : string.Empty;
            string rawUploadId = form.TryGetValue("uploadId", out var formUploadId) ? formUploadId.ToString() : string.Empty;
            if (!int.TryParse(form["chunkIndex"].ToString(), out int chunkIndex) ||
                !int.TryParse(form["totalChunks"].ToString(), out int totalChunks) ||
                chunkIndex < 0 || totalChunks < 1 || totalChunks > 200 || chunkIndex >= totalChunks)
            {
                return Results.BadRequest(new { error = "Invalid chunk index parameters." });
            }

            if (!Guid.TryParseExact(rawUploadId, "N", out Guid parsedUploadGuid))
            {
                return Results.BadRequest(new { error = "Invalid upload identifier." });
            }

            string uploadKey = $"{instanceId:N}:{parsedUploadGuid:N}";
            string fileName = Path.GetFileName(rawFileName);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return Results.BadRequest(new { error = "A valid file name is required." });
            }

            string? targetDirectory = GetSanitizedPath(serverDir, targetFolderRel);
            if (targetDirectory == null)
            {
                return Results.BadRequest(new { error = "Invalid upload directory path." });
            }

            string? destinationPath = GetSanitizedPath(serverDir, Path.Combine(targetFolderRel, fileName));
            if (destinationPath == null)
            {
                return Results.BadRequest(new { error = "Invalid upload destination path." });
            }

            if (!CanModifyProtectedFile(context, destinationPath, serverDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            IFormFile? chunk = form.Files.GetFile("chunk") ?? form.Files.FirstOrDefault();
            if (chunk == null || chunk.Length < 0 || chunk.Length > 33_554_432) // 32 MB safety cap per chunk
            {
                return Results.BadRequest(new { error = "Invalid upload chunk payload." });
            }

            if (!Directory.Exists(targetDirectory))
            {
                Directory.CreateDirectory(targetDirectory);
            }

            using var operation = await _operations.AcquireAsync(serverDir, cancellationToken: context.RequestAborted);
            CleanupExpiredChunkUploads();

            if (chunkIndex == 0)
            {
                string staged = destinationPath + $".{parsedUploadGuid:N}.part";
                if (_activeChunkUploads.TryRemove(uploadKey, out ChunkUploadState? previousState) &&
                    File.Exists(previousState.StagedPath))
                {
                    File.Delete(previousState.StagedPath);
                }

                try
                {
                    await using (var targetStream = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await chunk.CopyToAsync(targetStream, context.RequestAborted);
                    }

                    if (totalChunks == 1)
                    {
                        PocketMC.Domain.Storage.FileUtils.PromoteFile(staged, destinationPath);
                        _auditLogService.Log(context.User.Identity?.Name, "file.upload", instanceId, Path.GetRelativePath(serverDir, destinationPath));
                        return Results.Ok(new { success = true, completed = true, uploaded = 1 });
                    }

                    _activeChunkUploads[uploadKey] = new ChunkUploadState
                    {
                        StagedPath = staged,
                        DestinationPath = destinationPath,
                        NextChunkIndex = 1,
                        TotalBytesWritten = chunk.Length,
                        UpdatedAtUtc = DateTimeOffset.UtcNow
                    };
                    return Results.Ok(new { success = true, completed = false, nextChunkIndex = 1 });
                }
                catch
                {
                    if (File.Exists(staged)) File.Delete(staged);
                    _activeChunkUploads.TryRemove(uploadKey, out _);
                    throw;
                }
            }

            if (!_activeChunkUploads.TryGetValue(uploadKey, out ChunkUploadState? state) ||
                !string.Equals(state.DestinationPath, destinationPath, StringComparison.OrdinalIgnoreCase) ||
                state.NextChunkIndex != chunkIndex ||
                !File.Exists(state.StagedPath))
            {
                return Results.Conflict(new { error = "Chunk sequence mismatch or upload expired. Please retry the upload." });
            }

            if (state.TotalBytesWritten + chunk.Length > 524_288_000)
            {
                if (File.Exists(state.StagedPath)) File.Delete(state.StagedPath);
                _activeChunkUploads.TryRemove(uploadKey, out _);
                return Results.BadRequest(new { error = "Total upload size exceeds 500 MB limit." });
            }

            try
            {
                await using (var targetStream = new FileStream(state.StagedPath, FileMode.Append, FileAccess.Write, FileShare.None))
                {
                    await chunk.CopyToAsync(targetStream, context.RequestAborted);
                }

                state.TotalBytesWritten += chunk.Length;
                state.NextChunkIndex = chunkIndex + 1;
                state.UpdatedAtUtc = DateTimeOffset.UtcNow;

                if (chunkIndex == totalChunks - 1)
                {
                    PocketMC.Domain.Storage.FileUtils.PromoteFile(state.StagedPath, destinationPath);
                    _activeChunkUploads.TryRemove(uploadKey, out _);
                    _auditLogService.Log(context.User.Identity?.Name, "file.upload", instanceId, Path.GetRelativePath(serverDir, destinationPath));
                    return Results.Ok(new { success = true, completed = true, uploaded = 1 });
                }

                return Results.Ok(new { success = true, completed = false, nextChunkIndex = state.NextChunkIndex });
            }
            catch
            {
                if (File.Exists(state.StagedPath)) File.Delete(state.StagedPath);
                _activeChunkUploads.TryRemove(uploadKey, out _);
                throw;
            }
        });

        // ---------------------------------------------------------
        // Backups Endpoints
        // ---------------------------------------------------------
        api.MapGet("/instances/{instanceId:guid}/backups", (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteServerBackups))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            var metadata = _instanceRegistry?.GetById(instanceId);
            if (string.IsNullOrEmpty(serverDir) || metadata == null || !Directory.Exists(serverDir)) return Results.NotFound(new { error = "Instance folder not found" });

            var list = new List<RemoteBackupDto>();
            var defaultDir = Path.Combine(serverDir, "backups");
            var customDir = metadata.CustomBackupDirectory;

            var directoriesToScan = new List<string> { defaultDir };
            if (!string.IsNullOrWhiteSpace(customDir) && customDir != defaultDir && Directory.Exists(customDir))
            {
                directoriesToScan.Add(customDir);
            }

            var zipFiles = new List<string>();
            foreach (var dir in directoriesToScan)
            {
                if (Directory.Exists(dir))
                {
                    try { zipFiles.AddRange(Directory.GetFiles(dir, "*.zip")); } catch { }
                }
            }

            var uniqueZips = zipFiles
                .Select(f => new FileInfo(f))
                .GroupBy(fi => fi.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(fi => !string.IsNullOrWhiteSpace(customDir) && fi.FullName.StartsWith(customDir, StringComparison.OrdinalIgnoreCase)).First())
                .OrderByDescending(fi => fi.CreationTime)
                .ToList();

            var manifest = PocketMC.Domain.Models.BackupManifest.Load(serverDir);
            bool isRunning = _activeBackups.TryGetValue(instanceId, out bool r) && r;

            foreach (var fi in uniqueZips)
            {
                var metaEntry = manifest.Entries.FirstOrDefault(e =>
                    string.Equals(e.FileName, fi.Name, StringComparison.OrdinalIgnoreCase));

                if (isRunning && metaEntry == null && (DateTime.Now - fi.CreationTime).TotalMinutes < 5)
                {
                    continue; // Skip the partial backup file currently being generated
                }

                bool isDefault = fi.FullName.StartsWith(defaultDir, StringComparison.OrdinalIgnoreCase);

                var dto = new RemoteBackupDto
                {
                    Id = fi.Name,
                    FileName = fi.Name,
                    SizeBytes = fi.Length,
                    CreatedAt = fi.CreationTime,
                    Type = isDefault ? "Local" : "Custom",
                    IsAutomated = fi.Name.Contains("auto", StringComparison.OrdinalIgnoreCase)
                };

                if (metaEntry != null)
                {
                    dto.Version = metaEntry.Version.ToString();
                    dto.TriggerText = metaEntry.Trigger == PocketMC.Domain.Models.BackupTrigger.Manual ? "Manual" : "Scheduled";
                    dto.Label = metaEntry.Label ?? string.Empty;
                    dto.ServerVersion = metaEntry.MinecraftVersion;
                    dto.ServerType = metaEntry.ServerType;
                    dto.HasChecksum = metaEntry.Sha256Checksum != null;
                    dto.IntegrityVerified = metaEntry.IntegrityVerified;
                    dto.SizeDeltaBytes = metaEntry.SizeDeltaBytes;
                }

                list.Add(dto);
            }

            return Results.Ok(new { isBackupRunning = isRunning, backups = list });
        });

        api.MapPost("/instances/{instanceId:guid}/backups", (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteServerBackups))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var serverDir = _instanceRegistry?.GetPath(instanceId);
            var metadata = _instanceRegistry?.GetById(instanceId);
            if (string.IsNullOrEmpty(serverDir) || metadata == null || !Directory.Exists(serverDir)) return Results.NotFound(new { error = "Instance folder not found" });

            if (_backupService == null) return Results.BadRequest(new { error = "Backup service is unavailable" });

            if (!_activeBackups.TryAdd(instanceId, true))
            {
                return Results.Conflict(new { error = "A backup is already running for this instance." });
            }

            _auditLogService.Log(context.User.Identity?.Name, "backup.create", instanceId, "Background Backup");

            _ = Task.Run(async () =>
            {
                try
                {
                    await _backupService.RunBackupAsync(metadata, serverDir, isManualBackup: true);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Background backup failed for instance {InstanceId}", instanceId);
                }
                finally
                {
                    _activeBackups.TryRemove(instanceId, out _);
                }
            });

            return Results.Ok(new { success = true, fileName = "Started in background" });
        });

        app.Map("/ws/instances/{instanceId:guid}/console", async (HttpContext context, Guid instanceId) =>
        {
            if (!HasInstanceAccess(context, instanceId) || !HasPermission(context, u => u.AllowRemoteConsoleCommands))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await _webSocketHandler.HandleAsync(context, instanceId, () => IsSessionValid(context.User) && HasInstanceAccess(context, instanceId) && HasPermission(context, u => u.AllowRemoteConsoleCommands));
        });
    }


    private static IResult ToActionResult(RemoteControlActionResult result)
    {
        if (result.Success)
        {
            return Results.Ok(new { ok = true });
        }

        return result.Failure switch
        {
            RemoteControlActionFailure.NotFound => Results.NotFound(new { error = result.Message }),
            RemoteControlActionFailure.NotRunning => Results.NotFound(new { error = result.Message }),
            RemoteControlActionFailure.Disabled => Results.StatusCode(StatusCodes.Status403Forbidden),
            _ => Results.BadRequest(new { error = result.Message })
        };
    }



    private RemoteDashboardStatus BuildDashboardStatus(HttpContext context)
    {
        RemoteControlSettings settings = _applicationState.Settings.RemoteControl;
        RemoteTunnelStatus tunnelStatus = _tunnelManager.GetStatus();
        return new RemoteDashboardStatus
        {
            Enabled = settings.Enabled,
            HostRunning = IsRunning,
            Port = settings.Port,
            AccessMode = settings.AccessMode,
            LocalUrls = _localNetworkAddressService.GetLocalUrls(settings.Port),
            PublicUrl = tunnelStatus.PublicUrl,
            TunnelRunning = tunnelStatus.IsRunning,
            TunnelError = tunnelStatus.ErrorMessage,
            AllowRemoteConsoleCommands = HasPermission(context, u => u.AllowRemoteConsoleCommands),
            AllowRemotePlayerActions = HasPermission(context, u => u.AllowRemotePlayerActions),
            AllowRemoteServerSettings = HasPermission(context, u => u.AllowRemoteServerSettings),
            AllowRemoteServerAddons = HasPermission(context, u => u.AllowRemoteServerAddons),
            AllowRemoteFileManager = HasPermission(context, u => u.AllowRemoteFileManager),
            AllowRemoteServerBackups = HasPermission(context, u => u.AllowRemoteServerBackups)
        };
    }

    private bool IsSessionValid(ClaimsPrincipal? principal)
    {
        var settings = _applicationState.Settings.RemoteControl;
        if (!settings.RequireAuthentication) return true;
        if (principal?.Identity?.IsAuthenticated != true || principal.FindFirstValue("SecurityStamp") != settings.SecurityStamp) return false;
        string? session = principal.FindFirstValue("SessionId");
        if (session == null || _revokedSessions.ContainsKey(session)) return false;
        string? userId = principal.FindFirstValue("UserId");
        string? hash = settings.PasswordHash, name = settings.Username;
        if (userId != "Admin")
        {
            var user = settings.Users?.FirstOrDefault(u => u.Id == userId);
            if (user == null) return false;
            hash = user.PasswordHash; name = user.Username;
        }
        return principal.FindFirstValue("CredentialVersion") == RemoteAuthenticationService.CredentialVersion(hash, name);
    }

    private static string? ResolveInstalledAddon(string serverDir, string relativePath)
    {
        string? target = PathSafety.ValidateContainedPath(serverDir, relativePath);
        if (target == null) return null;
        string normalized = Path.GetRelativePath(serverDir, target).Replace('\\', '/');
        return GetInstalledAddonsForInstance(serverDir).Any(a => string.Equals(a.FilePath, normalized, StringComparison.OrdinalIgnoreCase)) ? target : null;
    }

    private bool IsAdmin(HttpContext context)
    {
        var settings = _applicationState.Settings.RemoteControl;
        if (!settings.RequireAuthentication) return true;

        if (!context.User.Identity?.IsAuthenticated ?? true) return false;

        var role = context.User.FindFirstValue(ClaimTypes.Role);
        return string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase);
    }

    private RemoteControlUser? GetAuthenticatedUser(HttpContext context)
    {
        var settings = _applicationState.Settings.RemoteControl;
        var userId = context.User.FindFirstValue("UserId");
        if (string.IsNullOrEmpty(userId)) return null;

        return settings.Users?.FirstOrDefault(u => u.Id == userId);
    }

    private bool HasInstanceAccess(HttpContext context, Guid instanceId)
    {
        if (IsAdmin(context)) return true;

        var user = GetAuthenticatedUser(context);
        if (user == null) return false;

        return user.CanAccessInstance(instanceId);
    }

    private bool HasPermission(HttpContext context, Func<RemoteControlUser, bool> userPerm)
    {
        if (IsAdmin(context)) return true;

        var user = GetAuthenticatedUser(context);
        if (user == null) return false;

        return userPerm(user);
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContext context)
    {
        if (context.Request.ContentLength == 0)
        {
            return default;
        }

        int limit = context.Request.Path.Value?.EndsWith("/files/content", StringComparison.Ordinal) == true ? 1_100_000 : 16_384;
        if (context.Request.ContentLength > limit) throw new InvalidDataException("JSON payload exceeds 16 KB.");
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[4096];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
        {
            if (buffer.Length + read > limit) throw new InvalidDataException("JSON payload exceeds 16 KB.");
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0) return default;
        return JsonSerializer.Deserialize<T>(buffer.ToArray(), JsonOptions);
    }

    private static List<RemoteAddonDto> GetInstalledAddonsForInstance(string serverDir)
    {
        var result = new List<RemoteAddonDto>();
        string[] subdirs = new[] { "plugins", "mods", "behavior_packs", "resource_packs" };

        foreach (var dirName in subdirs)
        {
            string dirPath = Path.Combine(serverDir, dirName);
            if (!Directory.Exists(dirPath)) continue;

            var dirInfo = new DirectoryInfo(dirPath);
            foreach (var file in dirInfo.GetFiles("*.*", SearchOption.TopDirectoryOnly))
            {
                string ext = file.Extension.ToLowerInvariant();
                if (ext == ".jar" || ext == ".phar" || ext == ".mcpack" || ext == ".zip")
                {
                    string name = file.Name;
                    if (ext == ".jar")
                    {
                        try
                        {
                            var meta = JavaModMetadataService.ScanJar(file.FullName);
                            if (!string.IsNullOrWhiteSpace(meta?.DisplayName))
                            {
                                name = meta.DisplayName;
                            }
                        }
                        catch { }
                    }

                    string type = "pack";
                    if (dirName == "plugins") type = "plugin";
                    else if (dirName == "mods") type = "mod";

                    string relPath = Path.Combine(dirName, file.Name).Replace('\\', '/');
                    result.Add(new RemoteAddonDto
                    {
                        Name = name,
                        FilePath = relPath,
                        SizeKb = Math.Round(file.Length / 1024.0, 1),
                        LastModified = file.LastWriteTimeUtc.ToString("o"),
                        AddonType = type
                    });
                }
            }

            foreach (var subDir in dirInfo.GetDirectories())
            {
                string type = "pack";
                if (dirName == "plugins") type = "plugin";
                else if (dirName == "mods") type = "mod";

                string relPath = Path.Combine(dirName, subDir.Name).Replace('\\', '/');
                result.Add(new RemoteAddonDto
                {
                    Name = subDir.Name,
                    FilePath = relPath,
                    SizeKb = 0,
                    LastModified = subDir.LastWriteTimeUtc.ToString("o"),
                    AddonType = type
                });
            }
        }

        return result;
    }

    private void CleanupExpiredChunkUploads()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddMinutes(-30);
        foreach (var entry in _activeChunkUploads)
        {
            if (entry.Value.UpdatedAtUtc < cutoff && _activeChunkUploads.TryRemove(entry.Key, out var expired))
            {
                try { if (File.Exists(expired.StagedPath)) File.Delete(expired.StagedPath); } catch { }
            }
        }
    }

    private static string? GetSanitizedPath(string baseDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir) || PathSafety.HasReparsePoint(baseDir)) return null;

        var normalizedRel = (relativePath ?? string.Empty).TrimStart('/', '\\');
        if (string.IsNullOrWhiteSpace(normalizedRel))
        {
            return Path.GetFullPath(baseDir);
        }

        return PathSafety.ValidateContainedPath(baseDir, normalizedRel);
    }

    // Files at the instance root that control what the server launches with (executable,
    // JVM args, op/whitelists). A sub-user holding only AllowRemoteFileManager must not be
    // able to rewrite them — that would defeat the granular AllowRemote* permission model.
    private static readonly HashSet<string> LaunchAffectingRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pocket-mc.json",
        "server.properties",
        "ops.json",
        "whitelist.json",
        "allowlist.json",
        "banned-players.json",
        "banned-ips.json",
        "win_args.txt",
        "user_jvm_args.txt",
        "unix_args.txt",
        "run.bat",
        "run.sh"
    };

    private bool CanModifyProtectedFile(HttpContext context, string? targetPath, string serverDir)
    {
        if (IsAdmin(context)) return true;
        if (string.IsNullOrEmpty(targetPath)) return true;

        string directory = Path.GetDirectoryName(Path.GetFullPath(targetPath))!;
        if (!string.Equals(directory, Path.GetFullPath(serverDir), StringComparison.OrdinalIgnoreCase))
        {
            return true; // Only instance-root files are protected; sub-folders are fine.
        }

        if (!LaunchAffectingRootFiles.Contains(Path.GetFileName(targetPath)))
        {
            return true;
        }

        // Rewriting a launch-affecting root file requires the server-settings permission.
        return HasPermission(context, u => u.AllowRemoteServerSettings);
    }
}

