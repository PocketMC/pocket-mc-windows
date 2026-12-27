using PocketMC.Application.Services.Shell;
using PocketMC.Domain.Models;
using System;
using System.Text.RegularExpressions;
using System.IO;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using System.Linq;
using System.Globalization;

using System.Net;
using PocketMC.Domain.Exceptions;
using PocketMC.Application.Interfaces.Mods;

namespace PocketMC.Infrastructure.Marketplace
{
    public class CurseForgeService : IAddonProvider
    {
        private readonly HttpClient _httpClient;
        private readonly ApplicationState _appState;
        private readonly ICurseForgeApiKeyDialogService _dialogService;
        private static string ApiBase => PocketMC.Infrastructure.Configuration.AppConfig.ProviderCurseForgeApi;

        public CurseForgeService(ApplicationState appState, HttpClient httpClient, ICurseForgeApiKeyDialogService dialogService)
        {
            _appState = appState;
            _httpClient = httpClient;
            _dialogService = dialogService;
        }

        public string Name => "CurseForge";

        private async Task<string?> GetActiveApiKeyAsync(bool promptIfMissing = true)
        {
            if (!string.IsNullOrWhiteSpace(_appState.Settings.CurseForgeApiKey))
            {
                return _appState.Settings.CurseForgeApiKey;
            }

            if (promptIfMissing)
            {
                return await _dialogService.PromptForApiKeyAsync();
            }

            return null;
        }

        private static int MapLoaderType(string loader) => loader.ToLowerInvariant() switch
        {
            "forge" => 1,
            "fabric" => 4,
            "quilt" => 5,
            "neoforge" => 6,
            _ => 0
        };

        private static bool FileNameMentionsLoaderSafely(string fileName, string loader)
        {
            string normalized = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();

            return loader.ToLowerInvariant() switch
            {
                "forge" => Regex.IsMatch(normalized, @"(^|[-_.])forge($|[-_.])", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100))
                           && !normalized.Contains("neoforge", StringComparison.OrdinalIgnoreCase),
                "neoforge" => Regex.IsMatch(normalized, @"(^|[-_.])neoforge($|[-_.])", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)),
                "fabric" => Regex.IsMatch(normalized, @"(^|[-_.])fabric($|[-_.])", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)),
                "quilt" => Regex.IsMatch(normalized, @"(^|[-_.])quilt($|[-_.])", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)),
                "bukkit" or "spigot" or "paper" or "purpur" or "folia" or "bungeecord" or "velocity" or "waterfall" => true,
                _ => false
            };
        }

        private static bool FileSupportsLoader(JsonNode fileNode, string loader)
        {
            if (string.IsNullOrWhiteSpace(loader)) return true;

            var normalizedLoader = loader.ToLowerInvariant();

            // Gather all game version names from metadata
            var allVersions = new List<string>();
            var gameVersions = fileNode["gameVersions"]?.AsArray();
            if (gameVersions != null)
            {
                foreach (var gv in gameVersions)
                {
                    var val = gv?.ToString();
                    if (!string.IsNullOrWhiteSpace(val)) allVersions.Add(val);
                }
            }

            var sortableVersions = fileNode["sortableGameVersions"]?.AsArray();
            if (sortableVersions != null)
            {
                foreach (var sortable in sortableVersions)
                {
                    var val = sortable?["gameVersionName"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(val)) allVersions.Add(val);
                }
            }

            if (normalizedLoader == "datapack")
            {
                var dpFileName = fileNode["fileName"]?.ToString();
                if (string.IsNullOrWhiteSpace(dpFileName) || !dpFileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var knownModLoaders = new[] { "forge", "neoforge", "fabric", "quilt" };
                bool hasOnlyModLoaderTag = allVersions.Any(v =>
                    knownModLoaders.Any(l =>
                        v.Equals(l, StringComparison.OrdinalIgnoreCase) ||
                        v.Contains($"-{l}", StringComparison.OrdinalIgnoreCase) ||
                        v.Contains($"{l}-", StringComparison.OrdinalIgnoreCase))) &&
                    !allVersions.Any(v => v.Contains("datapack", StringComparison.OrdinalIgnoreCase) || v.Contains("data pack", StringComparison.OrdinalIgnoreCase));

                return !hasOnlyModLoaderTag;
            }

            // Check if the requested loader is directly supported in metadata
            bool metaMatches = allVersions.Any(v =>
                v.Equals(normalizedLoader, StringComparison.OrdinalIgnoreCase) ||
                v.Contains($"-{normalizedLoader}", StringComparison.OrdinalIgnoreCase) ||
                v.Contains($"{normalizedLoader}-", StringComparison.OrdinalIgnoreCase)
            );

            if (metaMatches)
            {
                return true;
            }

            // Prefer API metadata: if any loader metadata is present but it didn't match the requested one,
            // we should NOT fall back to filename matching.
            var knownLoaders = new[] { "forge", "neoforge", "fabric", "quilt" };
            bool hasAnyLoaderMetadata = allVersions.Any(v =>
                knownLoaders.Any(l =>
                    v.Equals(l, StringComparison.OrdinalIgnoreCase) ||
                    v.Contains($"-{l}", StringComparison.OrdinalIgnoreCase) ||
                    v.Contains($"{l}-", StringComparison.OrdinalIgnoreCase)
                )
            );

            if (hasAnyLoaderMetadata)
            {
                return false;
            }

            // Last-resort heuristic filename matching
            var fileName = fileNode["fileName"]?.ToString();
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return FileNameMentionsLoaderSafely(fileName, loader);
            }

            return false;
        }

        public async Task<List<ModrinthHit>> SearchAsync(string type, string mcVersion, string loader, string query = "", int offset = 0, int sortField = 2, string sortOrder = "desc", int? categoryId = null)
        {
            string? apiKey = await GetActiveApiKeyAsync(promptIfMissing: false);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new CurseForgeApiKeyException("CurseForge API Key is required to search and install addons.", isMissingKey: true);
            }

            string classId = type switch
            {
                "project_type:mod" => "6",
                "project_type:modpack" => "4471",
                "project_type:plugin" => "5",
                "project_type:world" => "17",
                "6945" => "6945",
                "12" => "12",
                _ => "6"
            };

            var mcCandidates = (type is "project_type:plugin" or "6945" or "12" or "project_type:world")
                ? ModrinthService.BuildMinecraftVersionCandidates(mcVersion)
                : new[] { mcVersion };

            foreach (var mcCand in mcCandidates)
            {
                string url = $"{ApiBase}/mods/search?gameId=432&classId={classId}&sortField={sortField}&sortOrder={sortOrder}&pageSize=20&index={offset}";
                if ((classId == "6" || classId == "4471") && !string.IsNullOrWhiteSpace(loader) && MapLoaderType(loader) != 0)
                {
                    url += $"&modLoaderType={MapLoaderType(loader)}";
                }

                if (categoryId.HasValue)
                {
                    url += $"&categoryId={categoryId.Value}";
                }

                if (!string.IsNullOrEmpty(mcCand) && mcCand != "*")
                    url += $"&gameVersion={Uri.EscapeDataString(mcCand)}";

                if (!string.IsNullOrEmpty(query))
                    url += $"&searchFilter={Uri.EscapeDataString(query)}";

                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Add("x-api-key", apiKey);

                var httpResponse = await _httpClient.SendAsync(request);

                if (!httpResponse.IsSuccessStatusCode)
                {
                    string errorText = await httpResponse.Content.ReadAsStringAsync();
                    if (httpResponse.StatusCode == HttpStatusCode.Forbidden ||
                        httpResponse.StatusCode == HttpStatusCode.Unauthorized ||
                        errorText.Contains("API Key", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new CurseForgeApiKeyException($"Forbidden: API Key missing or invalid ({(int)httpResponse.StatusCode}).", isMissingKey: false);
                    }

                    throw new MarketplaceException($"CurseForge API request failed ({(int)httpResponse.StatusCode}): {errorText}");
                }

                var rootNode = await httpResponse.Content.ReadFromJsonAsync<JsonNode>();
                if (rootNode == null) continue;

                var data = rootNode["data"]?.AsArray();
                var results = new List<ModrinthHit>();

                if (data != null)
                {
                    foreach (var item in data)
                    {
                        if (item == null) continue;

                        string icon = "";
                        var logoNode = item["logo"];
                        if (logoNode is JsonObject logoObj)
                        {
                            icon = logoObj["thumbnailUrl"]?.ToString() ?? logoObj["url"]?.ToString() ?? "";
                        }

                        int safeDownloads = 0;
                        var dlNode = item["downloadCount"];
                        if (dlNode != null && double.TryParse(dlNode.ToString(), out double parsedDl))
                        {
                            safeDownloads = parsedDl > int.MaxValue ? int.MaxValue : (int)parsedDl;
                        }

                        string modId = item["id"]?.ToString() ?? "";
                        results.Add(new ModrinthHit
                        {
                            Title = item["name"]?.ToString() ?? "Unknown",
                            Description = item["summary"]?.ToString() ?? "",
                            IconUrl = icon,
                            ProjectId = modId,
                            Slug = item["slug"]?.ToString() ?? modId,
                            Downloads = safeDownloads
                        });
                    }
                }

                if (results.Count > 0)
                {
                    return results;
                }
            }

            return new List<ModrinthHit>();
        }

        async Task<MarketplaceVersion?> IAddonProvider.GetLatestVersionAsync(string projectId, string mcVersion, IReadOnlyList<string> loaderCandidates)
        {
            var mcCandidates = ModrinthService.BuildMinecraftVersionCandidates(mcVersion);
            if (mcCandidates.Count == 0) mcCandidates = new List<string> { "" };

            if (loaderCandidates == null || loaderCandidates.Count == 0)
            {
                foreach (var candidate in mcCandidates)
                {
                    var res = await GetLatestVersionWithProjectInfoAsync(projectId, candidate, "");
                    if (res != null)
                    {
                        var mv = MapToMarketplaceVersion(res.Value.File, res.Value.Project);
                        mv.MatchedMinecraftVersion = !string.IsNullOrEmpty(candidate) ? candidate : ExtractMinecraftVersion(res.Value.File);
                        mv.SelectedLoader = ExtractLoader(res.Value.File);
                        return mv;
                    }
                }
                return null;
            }

            foreach (var candidate in mcCandidates)
            {
                foreach (var loader in loaderCandidates)
                {
                    var res = await GetLatestVersionWithProjectInfoAsync(projectId, candidate, loader);
                    if (res != null)
                    {
                        var mv = MapToMarketplaceVersion(res.Value.File, res.Value.Project);
                        mv.SelectedLoader = loader;
                        mv.MatchedMinecraftVersion = !string.IsNullOrEmpty(candidate) ? candidate : ExtractMinecraftVersion(res.Value.File);
                        return mv;
                    }
                }
            }

            return null;
        }

        async Task<MarketplaceVersion?> IAddonProvider.GetLatestVersionAsync(string projectId, string mcVersion, string loader)
        {
            var mcCandidates = ModrinthService.BuildMinecraftVersionCandidates(mcVersion);
            if (mcCandidates.Count == 0) mcCandidates = new List<string> { "" };

            foreach (var candidate in mcCandidates)
            {
                var result = await GetLatestVersionWithProjectInfoAsync(projectId, candidate, loader);
                if (result != null) return MapToMarketplaceVersion(result.Value.File, result.Value.Project);
            }
            return null;
        }

        public async Task<MarketplaceVersion?> GetVersionByIdAsync(string versionId)
        {
            // versionId in CurseForge refers to the file ID.
            // We need to fetch the file details, but usually we need the project ID too.
            // CurseForge API allows fetching a single file by ID.
            try
            {
                string? apiKey = await GetActiveApiKeyAsync();
                if (string.IsNullOrEmpty(apiKey)) return null;

                // We don't have project ID easily if we only have file ID, unless we search or use another endpoint.
                // However, our resolver usually has both Project ID and Version ID from the parent's dependency node.
                // Let's assume the versionId might be "projectID:fileID" for CFP
                string projectId = "";
                string fileId = versionId;
                if (versionId.Contains(':'))
                {
                    var parts = versionId.Split(':');
                    projectId = parts[0];
                    fileId = parts[1];
                }

                string url = $"{ApiBase}/mods/{projectId}/files/{fileId}";
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Add("x-api-key", apiKey);

                var httpResponse = await _httpClient.SendAsync(request);
                if (!httpResponse.IsSuccessStatusCode) return null;

                var rootNode = await httpResponse.Content.ReadFromJsonAsync<JsonNode>();
                var fileNode = rootNode?["data"];
                if (fileNode == null) return null;

                var projectInfo = await GetProjectInfoAsync(projectId);
                if (!await ResolveDownloadUrlAsync(fileNode, projectId, apiKey)) return null;
                return MapToMarketplaceVersion(fileNode, projectInfo);
            }
            catch
            {
                return null;
            }
        }

        public async Task<MarketplaceProjectInfo?> GetProjectInfoAsync(string projectId)
        {
            try
            {
                string? apiKey = await GetActiveApiKeyAsync();
                if (string.IsNullOrEmpty(apiKey)) return null;

                string url = $"{ApiBase}/mods/{projectId}";
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Add("x-api-key", apiKey);

                var httpResponse = await _httpClient.SendAsync(request);
                if (!httpResponse.IsSuccessStatusCode) return null;

                var rootNode = await httpResponse.Content.ReadFromJsonAsync<JsonNode>();
                var data = rootNode?["data"];
                if (data == null) return null;

                return new MarketplaceProjectInfo
                {
                    Id = data["id"]?.ToString() ?? "",
                    Title = data["name"]?.ToString() ?? "",
                    Slug = data["slug"]?.ToString() ?? "",
                    IconUrl = data["logo"]?["thumbnailUrl"]?.ToString(),
                    ProjectType = MapClassIdToProjectType(data["classId"])
                };
            }
            catch
            {
                return null;
            }
        }

        private MarketplaceVersion MapToMarketplaceVersion(JsonNode fileNode, MarketplaceProjectInfo? project)
        {
            long fileId = long.Parse(fileNode["id"]!.ToString());
            string fileName = fileNode["fileName"]?.ToString() ?? "mod.jar";
            string downloadUrl = fileNode["downloadUrl"]?.ToString() ?? "";
            
            var v = new MarketplaceVersion
            {
                Id = fileId.ToString(),
                Name = fileNode["displayName"]?.ToString() ?? "Latest",
                ProjectId = project?.Id ?? fileNode["modId"]?.ToString() ?? "",
                ProjectTitle = project?.Title ?? "Unknown Project",
                FileName = fileName,
                DownloadUrl = downloadUrl,
                ReleaseType = MapReleaseType(fileNode["releaseType"]),
                IconUrl = project?.IconUrl,
                ProjectType = project?.ProjectType
            };

            (v.Hash, v.HashType) = GetPreferredHash(fileNode);
            v.Sha1Hash = string.Equals(v.HashType, "sha1", StringComparison.OrdinalIgnoreCase) ? v.Hash : null;
            if (!v.ReleaseType.Equals("release", StringComparison.OrdinalIgnoreCase))
            {
                v.Warnings.Add($"Only a {v.ReleaseType} CurseForge file is available for this selection. Review before installing.");
            }

            var deps = fileNode["dependencies"]?.AsArray();
            if (deps != null)
            {
                foreach (var dep in deps)
                {
                    if (dep == null) continue;
                    int typeInt = dep["relationType"]?.GetValue<int>() ?? 0;
                    DependencyType type = typeInt switch
                    {
                        1 => DependencyType.Embedded,
                        2 => DependencyType.Optional,
                        3 => DependencyType.Required,
                        5 => DependencyType.Incompatible,
                        _ => DependencyType.Optional
                    };

                    v.Dependencies.Add(new MarketplaceDependency
                    {
                        ProjectId = dep["modId"]?.ToString() ?? "",
                        Type = type
                    });
                }
            }

            return v;
        }

        private static string? MapClassIdToProjectType(JsonNode? classIdNode)
        {
            if (classIdNode == null || !int.TryParse(classIdNode.ToString(), out int classId))
            {
                return null;
            }

            return classId switch
            {
                6945 => "datapack",
                12 => "resourcepack",
                6 => "mod",
                5 => "plugin",
                4471 => "modpack",
                17 => "world",
                6552 => "shader",
                _ => null
            };
        }

        private async Task<(JsonNode File, MarketplaceProjectInfo Project)?> GetLatestVersionWithProjectInfoAsync(string projectId, string mcVersion, string loader)
        {
            try
            {
                if (string.IsNullOrEmpty(projectId)) return null;

                string? apiKey = await GetActiveApiKeyAsync();
                if (string.IsNullOrEmpty(apiKey)) return null;

                var projectInfo = await GetProjectInfoAsync(projectId);
                if (projectInfo == null) return null;

                string url = $"{ApiBase}/mods/{projectId}/files";
                if (!string.IsNullOrEmpty(mcVersion) && mcVersion != "*")
                    url += $"?gameVersion={Uri.EscapeDataString(mcVersion)}";

                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Add("x-api-key", apiKey);

                var httpResponse = await _httpClient.SendAsync(request);
                if (!httpResponse.IsSuccessStatusCode) return null;

                var rootNode = await httpResponse.Content.ReadFromJsonAsync<JsonNode>();
                var files = rootNode?["data"]?.AsArray();
                if (files == null || files.Count == 0) return null;

                var matchingFiles = new List<JsonNode>();
                foreach (var file in files)
                {
                    if (file == null || file["isAvailable"]?.GetValue<bool>() == false) continue;
                    if (string.Equals(projectInfo.ProjectType, "resourcepack", StringComparison.OrdinalIgnoreCase)
                        && !FileSupportsMinecraftVersion(file, mcVersion)) continue;
                    if (string.IsNullOrWhiteSpace(loader) || FileSupportsLoader(file, loader))
                    {
                        matchingFiles.Add(file);
                    }
                }

                if (matchingFiles.Count == 0)
                {
                    return null;
                }

                IEnumerable<JsonNode> preferredPool = matchingFiles;
                if (string.Equals(projectInfo.ProjectType, "datapack", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(projectInfo.ProjectType, "resourcepack", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(projectInfo.ProjectType, "world", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(loader, "datapack", StringComparison.OrdinalIgnoreCase))
                {
                    var zipPool = preferredPool.Where(file =>
                        file["fileName"]?.ToString()?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true).ToList();
                    if (zipPool.Count > 0)
                    {
                        preferredPool = zipPool;
                    }
                }
                else if (string.Equals(projectInfo.ProjectType, "mod", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(projectInfo.ProjectType, "plugin", StringComparison.OrdinalIgnoreCase))
                {
                    var jarPool = preferredPool.Where(file =>
                        file["fileName"]?.ToString()?.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) == true).ToList();
                    if (jarPool.Count > 0)
                    {
                        preferredPool = jarPool;
                    }
                }

                foreach (var file in OrderPreferredFiles(preferredPool))
                {
                    if (await ResolveDownloadUrlAsync(file, projectId, apiKey))
                        return (file, projectInfo);
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        public async Task<ModrinthVersion?> GetLatestVersionAsync(string projectId, string mcVersion, string loader)
        {
            if (string.IsNullOrWhiteSpace(mcVersion)) mcVersion = "";
            (JsonNode File, MarketplaceProjectInfo Project)? result = null;
            foreach (var candidate in ModrinthService.BuildMinecraftVersionCandidates(mcVersion))
            {
                result = await GetLatestVersionWithProjectInfoAsync(projectId, candidate, loader);
                if (result != null) break;
            }
            if (result == null) return null;

            var mv = MapToMarketplaceVersion(result.Value.File, result.Value.Project);
            return new ModrinthVersion
            {
                Id = mv.Id,
                Name = mv.Name,
                ProjectId = mv.ProjectId,
                Files = new List<ModrinthFile>
                {
                    new ModrinthFile
                    {
                        Url = mv.DownloadUrl,
                        FileName = mv.FileName,
                        IsPrimary = true,
                        Hashes = string.IsNullOrWhiteSpace(mv.Hash) || string.IsNullOrWhiteSpace(mv.HashType)
                            ? new Dictionary<string, string>()
                            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                [mv.HashType] = mv.Hash
                            }
                    }
                },
                VersionType = mv.ReleaseType ?? "release"
            };
        }

        // CurseForge documents gameVersion as a string, not a floating-point number.
        // Preserve exact release labels (26.4 is distinct from 26.40, 26.4.1 and previews).
        private static bool FileSupportsMinecraftVersion(JsonNode file, string minecraftVersion)
        {
            if (string.IsNullOrWhiteSpace(minecraftVersion) || minecraftVersion == "*")
                return true;

            bool Matches(JsonNode? node) => string.Equals(node?.ToString(), minecraftVersion,
                StringComparison.OrdinalIgnoreCase);

            return (file["gameVersions"] as JsonArray)?.Any(Matches) == true ||
                   (file["sortableGameVersions"] as JsonArray)?.Any(version =>
                       Matches(version?["gameVersionName"]) || Matches(version?["gameVersion"])) == true;
        }

        private static IEnumerable<JsonNode> OrderPreferredFiles(IEnumerable<JsonNode> files)
        {
            return files.OrderByDescending(file => MapReleaseType(file["releaseType"]) == "release")
                .ThenByDescending(file => DateTimeOffset.TryParse(file["fileDate"]?.ToString(),
                    CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)
                    ? date : DateTimeOffset.MinValue)
                .ThenByDescending(file => long.TryParse(file["id"]?.ToString(), out long id) ? id : 0);
        }

        private async Task<bool> ResolveDownloadUrlAsync(JsonNode file, string projectId, string apiKey)
        {
            if (file["isAvailable"]?.GetValue<bool>() == false)
                return false;

            static bool IsDownloadUrl(string? value) =>
                Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo);

            string? url = file["downloadUrl"]?.ToString();
            if (IsDownloadUrl(url))
                return true;

            // An absent URL can mean distribution is restricted. Use only the official
            // download-url endpoint; never construct a CDN path from an ID or filename.
            if (!string.IsNullOrWhiteSpace(url) ||
                !long.TryParse(projectId, out long modId) || modId <= 0 ||
                !long.TryParse(file["id"]?.ToString(), out long fileId) || fileId <= 0)
                return false;

            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{ApiBase}/mods/{modId}/files/{fileId}/download-url");
            request.Headers.Add("x-api-key", apiKey);
            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return false;

            var result = await response.Content.ReadFromJsonAsync<JsonNode>();
            url = result?["data"]?.ToString();
            if (!IsDownloadUrl(url))
                return false;

            file["downloadUrl"] = url;
            return true;
        }

        private static string MapReleaseType(JsonNode? releaseTypeNode)
        {
            int releaseType = 1;
            if (releaseTypeNode != null)
            {
                int.TryParse(releaseTypeNode.ToString(), out releaseType);
            }

            return releaseType switch
            {
                2 => "beta",
                3 => "alpha",
                _ => "release"
            };
        }

        private static (string? Hash, string? HashType) GetPreferredHash(JsonNode fileNode)
        {
            var hashes = fileNode["hashes"]?.AsArray();
            if (hashes == null) return (null, null);

            foreach (var hash in hashes)
            {
                if (hash == null) continue;
                int algo = hash["algo"]?.GetValue<int>() ?? 0;
                string? value = hash["value"]?.ToString();
                if (algo == 1 && !string.IsNullOrWhiteSpace(value))
                {
                    return (value, "sha1");
                }
            }

            return (null, null);
        }

        private static string ExtractMinecraftVersion(JsonNode fileNode)
        {
            var gameVersions = fileNode["gameVersions"]?.AsArray();
            if (gameVersions != null)
            {
                foreach (var gv in gameVersions)
                {
                    var val = gv?.ToString();
                    if (!string.IsNullOrWhiteSpace(val) && Regex.IsMatch(val, @"^\d+\.\d+(\.\d+)?$"))
                    {
                        return val;
                    }
                }
            }
            return "";
        }

        private static string ExtractLoader(JsonNode fileNode)
        {
            var knownLoaders = new[] { "fabric", "forge", "neoforge", "quilt" };
            var gameVersions = fileNode["gameVersions"]?.AsArray();
            if (gameVersions != null)
            {
                foreach (var gv in gameVersions)
                {
                    var val = gv?.ToString();
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        var match = knownLoaders.FirstOrDefault(l => val.Equals(l, StringComparison.OrdinalIgnoreCase) ||
                                                                    val.Contains($"-{l}", StringComparison.OrdinalIgnoreCase) ||
                                                                    val.Contains($"{l}-", StringComparison.OrdinalIgnoreCase));
                        if (match != null) return match;
                    }
                }
            }

            var fileName = fileNode["fileName"]?.ToString();
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                var match = knownLoaders.FirstOrDefault(l => FileNameMentionsLoaderSafely(fileName, l));
                if (match != null) return match;
            }

            return "";
        }
    }
}
