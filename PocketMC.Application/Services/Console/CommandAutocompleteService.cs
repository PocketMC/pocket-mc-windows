using System;
using System.Collections.Generic;
using System.Linq;
using PocketMC.Application.Services.Players;
using PocketMC.Domain.Models;

namespace PocketMC.Application.Services.Console;

public enum CommandSuggestionKind
{
    Command,
    Subcommand,
    Argument,
    Player
}

public enum CommandArgType
{
    Literal,
    Player,
    TargetSelectorOrPlayer,
    Enum,
    Boolean,
    Gamerule,
    GameMode,
    Difficulty,
    TimePreset,
    WeatherType,
    Effect,
    Enchantment,
    ItemOrBlock,
    Coordinates,
    Integer,
    Text
}

public sealed record CommandArgumentSpec(
    string Name,
    bool IsRequired,
    CommandArgType Type,
    string[]? StaticValues = null,
    string? Description = null)
{
    public string DisplayToken => IsRequired ? $"<{Name}>" : $"[{Name}]";
}

public sealed record CommandRouteSpec(
    string[] PathPrefix,
    CommandArgumentSpec[] Arguments,
    string? Description = null);

public sealed record CommandDefinition(
    string Name,
    string Description,
    EngineFamily[] Engines,
    CommandArgumentSpec[] DefaultArgs,
    CommandRouteSpec[]? Routes = null,
    string[]? Aliases = null,
    bool PaperOrPluginOnly = false);

public sealed record CommandSuggestionItem(
    string DisplayText,
    string InsertText,
    string Description,
    CommandSuggestionKind Kind,
    bool AppendTrailingSpace)
{
    public string KindBadge => Kind switch
    {
        CommandSuggestionKind.Command => "CMD",
        CommandSuggestionKind.Subcommand => "SUB",
        CommandSuggestionKind.Player => "PLAYER",
        _ => "ARG"
    };
}

public sealed record CommandAutocompleteResult(
    string? MatchedCommand,
    string? UsageSyntax,
    string? ActiveArgumentHint,
    string? CommandDescription,
    IReadOnlyList<CommandSuggestionItem> Suggestions,
    int ReplaceStartIndex,
    int ReplaceLength)
{
    public static CommandAutocompleteResult Empty { get; } = new(
        null,
        null,
        null,
        null,
        Array.Empty<CommandSuggestionItem>(),
        0,
        0);

    public bool ShouldShowPopup => Suggestions.Count > 0 || !string.IsNullOrEmpty(UsageSyntax);
}

public static class CommandAutocompleteService
{
    private static readonly string[] TargetSelectors =
    [
        "@a", "@p", "@r", "@s", "@e"
    ];

    private static readonly Dictionary<string, string> SelectorDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["@a"] = "All players",
        ["@p"] = "Nearest player",
        ["@r"] = "Random player",
        ["@s"] = "Command executor",
        ["@e"] = "All entities"
    };

    private static readonly string[] JavaGameModes = ["survival", "creative", "adventure", "spectator"];
    private static readonly string[] BedrockGameModes = ["survival", "creative", "adventure", "spectator", "default", "s", "c", "a"];
    private static readonly string[] Difficulties = ["peaceful", "easy", "normal", "hard"];
    private static readonly string[] TimePresets = ["day", "noon", "night", "midnight", "sunrise", "sunset"];
    private static readonly string[] WeatherTypes = ["clear", "rain", "thunder"];
    private static readonly string[] Booleans = ["true", "false"];

    private static readonly string[] CommonEffects =
    [
        "speed", "slowness", "haste", "mining_fatigue", "strength", "instant_health", "instant_damage",
        "jump_boost", "nausea", "regeneration", "resistance", "fire_resistance", "water_breathing",
        "invisibility", "blindness", "night_vision", "hunger", "weakness", "poison", "wither",
        "health_boost", "absorption", "saturation", "glowing", "levitation", "luck", "slow_falling",
        "conduit_power", "dolphins_grace", "hero_of_the_village", "darkness"
    ];

    private static readonly string[] CommonEnchantments =
    [
        "protection", "fire_protection", "feather_falling", "blast_protection", "projectile_protection",
        "respiration", "aqua_affinity", "thorns", "depth_strider", "frost_walker", "sharpness",
        "smite", "bane_of_arthropods", "knockback", "fire_aspect", "looting", "sweeping_edge",
        "efficiency", "silk_touch", "unbreaking", "fortune", "power", "punch", "flame", "infinity",
        "luck_of_the_sea", "lure", "loyalty", "impaling", "riptide", "channeling", "mending"
    ];

    private static readonly string[] CommonItems =
    [
        "diamond", "diamond_sword", "diamond_pickaxe", "netherite_ingot", "emerald", "gold_ingot",
        "iron_ingot", "cooked_beef", "golden_apple", "enchanted_golden_apple", "ender_pearl",
        "elytra", "firework_rocket", "totem_of_undying", "torch", "oak_log", "cobblestone",
        "obsidian", "beacon", "command_block", "barrier"
    ];

    private static readonly Dictionary<string, (string Type, string Description)> JavaGamerules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["keepInventory"] = ("bool", "Keep inventory on death"),
        ["doDaylightCycle"] = ("bool", "Advance day/night cycle"),
        ["doWeatherCycle"] = ("bool", "Change weather automatically"),
        ["doMobSpawning"] = ("bool", "Spawn mobs naturally"),
        ["mobGriefing"] = ("bool", "Allow mobs to alter blocks"),
        ["pvp"] = ("bool", "Allow player-vs-player combat"),
        ["naturalRegeneration"] = ("bool", "Regenerate health when hunger is full"),
        ["doFireTick"] = ("bool", "Allow fire to spread and extinguish"),
        ["showDeathMessages"] = ("bool", "Display death messages in chat"),
        ["announceAdvancements"] = ("bool", "Announce advancements in chat"),
        ["commandBlockOutput"] = ("bool", "Notify admins when command blocks run"),
        ["doImmediateRespawn"] = ("bool", "Respawn without death screen"),
        ["doInsomnia"] = ("bool", "Spawn phantoms when players don't sleep"),
        ["doPatrolSpawning"] = ("bool", "Spawn pillager patrols"),
        ["doTraderSpawning"] = ("bool", "Spawn wandering traders"),
        ["randomTickSpeed"] = ("int", "Random block tick rate (default 3)"),
        ["spawnRadius"] = ("int", "World spawn protection radius"),
        ["playersSleepingPercentage"] = ("int", "Percentage of players needed to skip night")
    };

    private static readonly Dictionary<string, (string Type, string Description)> BedrockGamerules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["keepInventory"] = ("bool", "Keep inventory on death"),
        ["showCoordinates"] = ("bool", "Display player coordinates on HUD"),
        ["showDaysPlayed"] = ("bool", "Display days played counter"),
        ["doDaylightCycle"] = ("bool", "Advance day/night cycle"),
        ["doWeatherCycle"] = ("bool", "Change weather automatically"),
        ["doMobSpawning"] = ("bool", "Spawn mobs naturally"),
        ["mobGriefing"] = ("bool", "Allow mobs to alter blocks"),
        ["pvp"] = ("bool", "Allow player-vs-player combat"),
        ["naturalRegeneration"] = ("bool", "Regenerate health naturally"),
        ["doFireTick"] = ("bool", "Allow fire to spread"),
        ["fireDamage"] = ("bool", "Take damage from fire"),
        ["fallDamage"] = ("bool", "Take fall damage"),
        ["drowningDamage"] = ("bool", "Take drowning damage"),
        ["doImmediateRespawn"] = ("bool", "Respawn immediately without death screen"),
        ["showDeathMessages"] = ("bool", "Show death messages in chat"),
        ["commandBlockOutput"] = ("bool", "Broadcast command block output"),
        ["randomTickSpeed"] = ("int", "Random block tick rate (default 1)"),
        ["playersSleepingPercentage"] = ("int", "Percentage of players required to sleep")
    };

    private static readonly EngineFamily[] AllEngines =
    [
        EngineFamily.Vanilla, EngineFamily.Spigot, EngineFamily.Fabric, EngineFamily.Forge, EngineFamily.NeoForge,
        EngineFamily.Bedrock, EngineFamily.Pocketmine
    ];
    private static readonly EngineFamily[] JavaOnly =
    [
        EngineFamily.Vanilla, EngineFamily.Spigot, EngineFamily.Fabric, EngineFamily.Forge, EngineFamily.NeoForge
    ];
    private static readonly EngineFamily[] BedrockOnly = [EngineFamily.Bedrock];
    private static readonly EngineFamily[] JavaAndBedrock =
    [
        EngineFamily.Vanilla, EngineFamily.Spigot, EngineFamily.Fabric, EngineFamily.Forge, EngineFamily.NeoForge,
        EngineFamily.Bedrock
    ];
    private static readonly EngineFamily[] JavaAndPocketMine =
    [
        EngineFamily.Vanilla, EngineFamily.Spigot, EngineFamily.Fabric, EngineFamily.Forge, EngineFamily.NeoForge,
        EngineFamily.Pocketmine
    ];

    private static readonly IReadOnlyList<CommandDefinition> Catalog = BuildCatalog();

    public static IReadOnlyList<CommandDefinition> GetCommandsForEngine(string? serverType)
    {
        var compatibility = new EngineCompatibility(serverType ?? "Vanilla");
        bool includePaperExtras = compatibility.IsJavaEngine && compatibility.SupportsPlugins;

        return Catalog
            .Where(c => c.Engines.Contains(compatibility.Family) && (!c.PaperOrPluginOnly || includePaperExtras))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static CommandAutocompleteResult GetSuggestions(
        string? input,
        string? serverType,
        IReadOnlyList<string>? onlinePlayers = null,
        bool includeAllWhenEmpty = false)
    {
        string raw = input ?? string.Empty;
        if (string.IsNullOrWhiteSpace(raw) && !includeAllWhenEmpty)
        {
            return CommandAutocompleteResult.Empty;
        }

        IReadOnlyList<CommandDefinition> engineCommands = GetCommandsForEngine(serverType);
        IReadOnlyList<string> players = (onlinePlayers ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        TokenizedInput parsed = Tokenize(raw);

        // Case 1: Completing the command name (first token, no space after it yet)
        if (parsed.CompletedTokens.Count == 0)
        {
            string prefix = parsed.CurrentToken;
            IEnumerable<CommandSuggestionItem> query = engineCommands
                .SelectMany(cmd => ExpandCommandNameEntries(cmd, includeAliases: !string.IsNullOrEmpty(prefix)))
                .Where(entry => string.IsNullOrEmpty(prefix) ||
                                entry.DisplayText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                                entry.DisplayText.Contains(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.DisplayText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ThenBy(entry => entry.Description.StartsWith("Alias for ", StringComparison.Ordinal) ? 1 : 0)
                .ThenBy(entry => entry.DisplayText, StringComparer.OrdinalIgnoreCase);

            var matches = (string.IsNullOrEmpty(prefix) ? query : query.Take(20)).ToArray();

            CommandDefinition? exact = string.IsNullOrEmpty(prefix)
                ? null
                : FindCommand(engineCommands, prefix);

            string? usageSyntax = exact != null ? BuildUsageSyntax(exact, Array.Empty<string>(), out _) : null;
            string? activeHint = exact?.Description;

            return new CommandAutocompleteResult(
                exact?.Name,
                usageSyntax,
                activeHint,
                exact?.Description,
                matches,
                parsed.CurrentTokenStart,
                parsed.CurrentTokenLength);
        }

        // Case 2: Completing arguments for a matched command
        string commandToken = parsed.CompletedTokens[0];
        CommandDefinition? matchedCommand = FindCommand(engineCommands, commandToken);
        if (matchedCommand == null)
        {
            return CommandAutocompleteResult.Empty;
        }

        string[] argTokens = parsed.CompletedTokens.Skip(1).ToArray();
        var compatibility = new EngineCompatibility(serverType ?? "Vanilla");
        string usage = BuildUsageSyntax(matchedCommand, argTokens, out CommandArgumentSpec? activeArg);

        IReadOnlyList<CommandSuggestionItem> argSuggestions = BuildArgumentSuggestions(
            matchedCommand,
            argTokens,
            parsed.CurrentToken,
            compatibility,
            serverType,
            players,
            activeArg);

        string? hint = activeArg != null
            ? $"{activeArg.DisplayToken}{(string.IsNullOrEmpty(activeArg.Description) ? string.Empty : $": {activeArg.Description}")}"
            : matchedCommand.Description;

        return new CommandAutocompleteResult(
            matchedCommand.Name,
            usage,
            hint,
            matchedCommand.Description,
            argSuggestions,
            parsed.CurrentTokenStart,
            parsed.CurrentTokenLength);
    }

    public static (string NewText, int CaretIndex) ApplySuggestion(string currentInput, CommandAutocompleteResult result, CommandSuggestionItem item)
    {
        string input = currentInput ?? string.Empty;
        int start = Math.Clamp(result.ReplaceStartIndex, 0, input.Length);
        int length = Math.Clamp(result.ReplaceLength, 0, input.Length - start);

        string before = input[..start];
        string after = input[(start + length)..];

        bool needsSpace = item.AppendTrailingSpace && (after.Length == 0 || !char.IsWhiteSpace(after[0]));
        string insertion = needsSpace ? item.InsertText + " " : item.InsertText;
        string updated = before + insertion + after;
        int caret = before.Length + insertion.Length;
        return (updated, caret);
    }

    private static IEnumerable<CommandSuggestionItem> ExpandCommandNameEntries(CommandDefinition cmd, bool includeAliases)
    {
        bool expectsArgs = cmd.DefaultArgs.Length > 0 || (cmd.Routes?.Any(r => r.Arguments.Length > 0 || r.PathPrefix.Length > 0) ?? false);
        yield return new CommandSuggestionItem(
            cmd.Name,
            cmd.Name,
            cmd.Description,
            CommandSuggestionKind.Command,
            expectsArgs);

        if (includeAliases && cmd.Aliases != null)
        {
            foreach (string alias in cmd.Aliases)
            {
                yield return new CommandSuggestionItem(
                    alias,
                    alias,
                    $"Alias for {cmd.Name}: {cmd.Description}",
                    CommandSuggestionKind.Command,
                    expectsArgs);
            }
        }
    }

    private static CommandDefinition? FindCommand(IReadOnlyList<CommandDefinition> commands, string token)
    {
        foreach (CommandDefinition cmd in commands)
        {
            if (string.Equals(cmd.Name, token, StringComparison.OrdinalIgnoreCase))
            {
                return cmd;
            }

            if (cmd.Aliases != null && cmd.Aliases.Any(a => string.Equals(a, token, StringComparison.OrdinalIgnoreCase)))
            {
                return cmd;
            }
        }

        return null;
    }

    private static string BuildUsageSyntax(
        CommandDefinition cmd,
        string[] completedArgs,
        out CommandArgumentSpec? activeArg)
    {
        activeArg = null;

        if (cmd.Routes != null && cmd.Routes.Length > 0)
        {
            // Find exact or partial matching routes
            var matchingRoutes = cmd.Routes
                .Where(r => r.PathPrefix.Length >= completedArgs.Length
                    ? completedArgs.Select((t, i) => string.Equals(t, r.PathPrefix[i], StringComparison.OrdinalIgnoreCase)).All(x => x)
                    : r.PathPrefix.Select((p, i) => string.Equals(completedArgs[i], p, StringComparison.OrdinalIgnoreCase)).All(x => x))
                .ToArray();

            // Exact route whose prefix matches the leading completedArgs
            CommandRouteSpec? exactRoute = cmd.Routes
                .Where(r => completedArgs.Length >= r.PathPrefix.Length &&
                            r.PathPrefix.Select((p, i) => string.Equals(completedArgs[i], p, StringComparison.OrdinalIgnoreCase)).All(x => x))
                .OrderByDescending(r => r.PathPrefix.Length)
                .FirstOrDefault();

            if (exactRoute != null)
            {
                int argOffset = completedArgs.Length - exactRoute.PathPrefix.Length;
                if (argOffset >= 0 && argOffset < exactRoute.Arguments.Length)
                {
                    activeArg = exactRoute.Arguments[argOffset];
                }

                string prefixPart = exactRoute.PathPrefix.Length > 0
                    ? " " + string.Join(' ', exactRoute.PathPrefix)
                    : string.Empty;
                string argsPart = exactRoute.Arguments.Length > 0
                    ? " " + string.Join(' ', exactRoute.Arguments.Select(a => a.DisplayToken))
                    : string.Empty;
                return $"{cmd.Name}{prefixPart}{argsPart}";
            }

            if (matchingRoutes.Length > 0)
            {
                // Still completing a route literal (e.g., "time " or "whitelist ")
                var subOptions = matchingRoutes
                    .Where(r => r.PathPrefix.Length > completedArgs.Length)
                    .Select(r => r.PathPrefix[completedArgs.Length])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                if (subOptions.Length > 0)
                {
                    activeArg = new CommandArgumentSpec(
                        string.Join('|', subOptions),
                        true,
                        CommandArgType.Literal,
                        subOptions,
                        "Subcommand");
                    string prefixPart = completedArgs.Length > 0
                        ? " " + string.Join(' ', completedArgs)
                        : string.Empty;
                    return $"{cmd.Name}{prefixPart} <{string.Join('|', subOptions)}> ...";
                }
            }
        }

        if (completedArgs.Length < cmd.DefaultArgs.Length)
        {
            activeArg = cmd.DefaultArgs[completedArgs.Length];
        }

        string defaultArgsPart = cmd.DefaultArgs.Length > 0
            ? " " + string.Join(' ', cmd.DefaultArgs.Select(a => a.DisplayToken))
            : string.Empty;
        return $"{cmd.Name}{defaultArgsPart}";
    }

    private static IReadOnlyList<CommandSuggestionItem> BuildArgumentSuggestions(
        CommandDefinition cmd,
        string[] completedArgs,
        string currentToken,
        EngineCompatibility compatibility,
        string? serverType,
        IReadOnlyList<string> onlinePlayers,
        CommandArgumentSpec? activeArg)
    {
        var items = new List<CommandSuggestionItem>();
        string filter = currentToken.Trim('"');

        // 1. Subcommand literal suggestions when matching routes still have prefix tokens at completedArgs.Length
        if (cmd.Routes != null && cmd.Routes.Length > 0)
        {
            var matchingSubRoutes = cmd.Routes
                .Where(r => r.PathPrefix.Length > completedArgs.Length &&
                            completedArgs.Select((t, i) => string.Equals(t, r.PathPrefix[i], StringComparison.OrdinalIgnoreCase)).All(x => x))
                .ToArray();

            var seenSubs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CommandRouteSpec route in matchingSubRoutes)
            {
                string sub = route.PathPrefix[completedArgs.Length];
                if (!seenSubs.Add(sub))
                {
                    continue;
                }

                if (string.IsNullOrEmpty(filter) ||
                    sub.StartsWith(filter, StringComparison.OrdinalIgnoreCase) ||
                    sub.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    bool hasMoreAfter = route.PathPrefix.Length > completedArgs.Length + 1 || route.Arguments.Length > 0;
                    items.Add(new CommandSuggestionItem(
                        sub,
                        sub,
                        route.Description ?? "Subcommand",
                        CommandSuggestionKind.Subcommand,
                        hasMoreAfter));
                }
            }

            if (items.Count > 0)
            {
                return items
                    .OrderByDescending(i => i.DisplayText.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(i => i.DisplayText, StringComparer.OrdinalIgnoreCase)
                    .Take(16)
                    .ToArray();
            }
        }

        if (activeArg == null)
        {
            return Array.Empty<CommandSuggestionItem>();
        }

        bool hasMoreArgsAfter = HasMoreArgumentsAfterCurrent(cmd, completedArgs);

        // Special-case: gamerule value suggestion based on chosen rule name
        if (string.Equals(cmd.Name, "gamerule", StringComparison.OrdinalIgnoreCase) && completedArgs.Length == 1)
        {
            var rules = compatibility.Family == EngineFamily.Bedrock ? BedrockGamerules : JavaGamerules;
            if (rules.TryGetValue(completedArgs[0], out var ruleMeta) && ruleMeta.Type == "bool")
            {
                AddValueSuggestions(items, Booleans, filter, "Boolean value", CommandSuggestionKind.Argument, appendSpace: false);
                return items;
            }
        }

        // Special-case: help [command] suggests command names
        if (string.Equals(cmd.Name, "help", StringComparison.OrdinalIgnoreCase) && completedArgs.Length == 0)
        {
            foreach (CommandDefinition c in GetCommandsForEngine(serverType))
            {
                if (string.IsNullOrEmpty(filter) || c.Name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(new CommandSuggestionItem(c.Name, c.Name, c.Description, CommandSuggestionKind.Command, false));
                }
            }

            return items.Take(16).ToArray();
        }

        switch (activeArg.Type)
        {
            case CommandArgType.Player:
                AddPlayerSuggestions(items, onlinePlayers, serverType, filter, hasMoreArgsAfter);
                break;

            case CommandArgType.TargetSelectorOrPlayer:
                AddPlayerSuggestions(items, onlinePlayers, serverType, filter, hasMoreArgsAfter);
                if (compatibility.Family != EngineFamily.Pocketmine)
                {
                    foreach (string selector in TargetSelectors)
                    {
                        if (string.IsNullOrEmpty(filter) || selector.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                        {
                            items.Add(new CommandSuggestionItem(
                                selector,
                                selector,
                                SelectorDescriptions[selector],
                                CommandSuggestionKind.Argument,
                                hasMoreArgsAfter));
                        }
                    }
                }
                break;

            case CommandArgType.GameMode:
                string[] modes = compatibility.Family == EngineFamily.Bedrock ? BedrockGameModes : JavaGameModes;
                AddValueSuggestions(items, modes, filter, "Game mode", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                break;

            case CommandArgType.Difficulty:
                AddValueSuggestions(items, Difficulties, filter, "Server difficulty", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                break;

            case CommandArgType.TimePreset:
                AddValueSuggestions(items, TimePresets, filter, "Time preset", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                break;

            case CommandArgType.WeatherType:
                AddValueSuggestions(items, WeatherTypes, filter, "Weather state", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                break;

            case CommandArgType.Boolean:
                AddValueSuggestions(items, Booleans, filter, "Boolean value", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                break;

            case CommandArgType.Gamerule:
            {
                var rules = compatibility.Family == EngineFamily.Bedrock ? BedrockGamerules : JavaGamerules;
                foreach (var kvp in rules.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(filter) ||
                        kvp.Key.StartsWith(filter, StringComparison.OrdinalIgnoreCase) ||
                        kvp.Key.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    {
                        items.Add(new CommandSuggestionItem(
                            kvp.Key,
                            kvp.Key,
                            kvp.Value.Description,
                            CommandSuggestionKind.Argument,
                            true));
                    }
                }
                break;
            }

            case CommandArgType.Effect:
                AddValueSuggestions(items, CommonEffects, filter, "Status effect", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                break;

            case CommandArgType.Enchantment:
                AddValueSuggestions(items, CommonEnchantments, filter, "Enchantment", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                break;

            case CommandArgType.ItemOrBlock:
                AddValueSuggestions(items, CommonItems, filter, "Item / block", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                break;

            case CommandArgType.Enum:
                if (activeArg.StaticValues != null)
                {
                    AddValueSuggestions(items, activeArg.StaticValues, filter, activeArg.Description ?? "Option", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                }
                break;

            case CommandArgType.Coordinates:
                AddValueSuggestions(items, ["~ ~ ~"], filter, "Relative coordinates", CommandSuggestionKind.Argument, hasMoreArgsAfter);
                break;
        }

        return items
            .OrderByDescending(i => i.Kind == CommandSuggestionKind.Player ? 2 : 1)
            .ThenByDescending(i => i.DisplayText.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
            .ThenBy(i => i.DisplayText, StringComparer.OrdinalIgnoreCase)
            .Take(16)
            .ToArray();
    }

    private static bool HasMoreArgumentsAfterCurrent(CommandDefinition cmd, string[] completedArgs)
    {
        if (cmd.Routes != null && cmd.Routes.Length > 0)
        {
            CommandRouteSpec? exactRoute = cmd.Routes
                .Where(r => completedArgs.Length >= r.PathPrefix.Length &&
                            r.PathPrefix.Select((p, i) => string.Equals(completedArgs[i], p, StringComparison.OrdinalIgnoreCase)).All(x => x))
                .OrderByDescending(r => r.PathPrefix.Length)
                .FirstOrDefault();

            if (exactRoute != null)
            {
                int argOffset = completedArgs.Length - exactRoute.PathPrefix.Length;
                return argOffset + 1 < exactRoute.Arguments.Length;
            }
        }

        return completedArgs.Length + 1 < cmd.DefaultArgs.Length;
    }

    private static void AddPlayerSuggestions(
        List<CommandSuggestionItem> items,
        IReadOnlyList<string> onlinePlayers,
        string? serverType,
        string filter,
        bool appendSpace)
    {
        foreach (string player in onlinePlayers)
        {
            if (!string.IsNullOrEmpty(filter) &&
                !player.StartsWith(filter, StringComparison.OrdinalIgnoreCase) &&
                !player.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string insert = CommandFormatter.TryFormatPlayerName(player, serverType, out string formatted)
                ? formatted
                : player;

            items.Add(new CommandSuggestionItem(
                player,
                insert,
                "Online player",
                CommandSuggestionKind.Player,
                appendSpace));
        }
    }

    private static void AddValueSuggestions(
        List<CommandSuggestionItem> items,
        IEnumerable<string> values,
        string filter,
        string description,
        CommandSuggestionKind kind,
        bool appendSpace)
    {
        foreach (string value in values)
        {
            if (string.IsNullOrEmpty(filter) ||
                value.StartsWith(filter, StringComparison.OrdinalIgnoreCase) ||
                value.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new CommandSuggestionItem(value, value, description, kind, appendSpace));
            }
        }
    }

    internal static TokenizedInput Tokenize(string raw)
    {
        int index = 0;
        while (index < raw.Length && char.IsWhiteSpace(raw[index]))
        {
            index++;
        }

        if (index < raw.Length && raw[index] == '/')
        {
            index++;
        }

        var completed = new List<string>();
        int currentStart = index;
        bool inQuotes = false;
        var buffer = new System.Text.StringBuilder();

        for (int i = index; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                buffer.Append(ch);
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (buffer.Length > 0)
                {
                    completed.Add(buffer.ToString());
                    buffer.Clear();
                }

                currentStart = i + 1;
                continue;
            }

            if (buffer.Length == 0)
            {
                currentStart = i;
            }
            buffer.Append(ch);
        }

        if (raw.Length > index && char.IsWhiteSpace(raw[^1]) && !inQuotes)
        {
            currentStart = raw.Length;
            return new TokenizedInput(completed, string.Empty, currentStart, 0);
        }

        return new TokenizedInput(completed, buffer.ToString(), currentStart, raw.Length - currentStart);
    }

    internal sealed record TokenizedInput(
        IReadOnlyList<string> CompletedTokens,
        string CurrentToken,
        int CurrentTokenStart,
        int CurrentTokenLength);

    private static IReadOnlyList<CommandDefinition> BuildCatalog()
    {
        var playerArg = new CommandArgumentSpec("player", true, CommandArgType.Player, Description: "Online player name");
        var optPlayerArg = new CommandArgumentSpec("player", false, CommandArgType.Player, Description: "Target player (optional)");
        var targetArg = new CommandArgumentSpec("target", true, CommandArgType.TargetSelectorOrPlayer, Description: "Player or selector (@a, @p, @r, @s, @e)");
        var optTargetArg = new CommandArgumentSpec("target", false, CommandArgType.TargetSelectorOrPlayer, Description: "Player or selector");
        var messageArg = new CommandArgumentSpec("message", true, CommandArgType.Text, Description: "Message text");
        var reasonArg = new CommandArgumentSpec("reason", false, CommandArgType.Text, Description: "Optional reason");
        var coordsArg = new CommandArgumentSpec("x y z", true, CommandArgType.Coordinates, Description: "World coordinates or ~ ~ ~");
        var optCoordsArg = new CommandArgumentSpec("x y z", false, CommandArgType.Coordinates, Description: "Optional coordinates");

        return
        [
            new("help", "Displays available server commands and usage", AllEngines,
                [new("command|page", false, CommandArgType.Text, Description: "Command name or page number")],
                Aliases: ["?"]),

            new("list", "Lists currently connected players", AllEngines,
                [],
                Routes:
                [
                    new([], []),
                    new(["uuids"], [], "Also show player UUIDs (Java)")
                ]),

            new("stop", "Gracefully saves and stops the server", AllEngines, []),

            new("say", "Broadcasts a server message to all players", AllEngines, [messageArg]),

            new("me", "Broadcasts an action message in chat", AllEngines,
                [new("action", true, CommandArgType.Text, Description: "Action text")]),

            new("tell", "Sends a private message to a player", AllEngines,
                [playerArg, messageArg],
                Aliases: ["msg", "w"]),

            new("kick", "Disconnects a player from the server", AllEngines, [playerArg, reasonArg]),

            new("op", "Grants operator permissions to a player", AllEngines, [playerArg]),

            new("deop", "Revokes operator permissions from a player", AllEngines, [playerArg]),

            new("gamemode", "Sets a player's game mode", AllEngines,
                [
                    new("mode", true, CommandArgType.GameMode, Description: "survival, creative, adventure, spectator"),
                    optTargetArg
                ]),

            new("defaultgamemode", "Sets the default game mode for new players", AllEngines,
                [new("mode", true, CommandArgType.GameMode, Description: "Default game mode")]),

            new("difficulty", "Sets the world difficulty level", AllEngines,
                [new("difficulty", true, CommandArgType.Difficulty, Description: "peaceful, easy, normal, hard")]),

            new("time", "Queries or modifies the world time", AllEngines,
                [],
                Routes:
                [
                    new(["set"], [new("time", true, CommandArgType.TimePreset, Description: "day, noon, night, midnight, or ticks")], "Set world time"),
                    new(["add"], [new("amount", true, CommandArgType.Integer, Description: "Ticks to add")], "Add ticks to world time"),
                    new(["query"], [new("kind", true, CommandArgType.Enum, ["daytime", "gametime", "day"], "Time counter to query")], "Query world time")
                ]),

            new("weather", "Changes the current weather", AllEngines,
                [
                    new("type", true, CommandArgType.WeatherType, Description: "clear, rain, or thunder"),
                    new("duration", false, CommandArgType.Integer, Description: "Duration in seconds")
                ]),

            new("tp", "Teleports players or entities", AllEngines,
                [
                    targetArg,
                    new("destination|x y z", true, CommandArgType.TargetSelectorOrPlayer, Description: "Target player or coordinates")
                ],
                Aliases: ["teleport"]),

            new("give", "Gives an item to a player", AllEngines,
                [
                    targetArg,
                    new("item", true, CommandArgType.ItemOrBlock, Description: "Item identifier"),
                    new("count", false, CommandArgType.Integer, Description: "Item count")
                ]),

            new("clear", "Clears items from player inventories", AllEngines,
                [
                    optTargetArg,
                    new("item", false, CommandArgType.ItemOrBlock, Description: "Optional item filter"),
                    new("maxCount", false, CommandArgType.Integer, Description: "Maximum items to remove")
                ]),

            new("effect", "Adds or removes status effects", AllEngines,
                [],
                Routes:
                [
                    new(["give"],
                    [
                        targetArg,
                        new("effect", true, CommandArgType.Effect, Description: "Effect ID"),
                        new("seconds", false, CommandArgType.Integer, Description: "Duration in seconds"),
                        new("amplifier", false, CommandArgType.Integer, Description: "Effect level (0-255)"),
                        new("hideParticles", false, CommandArgType.Boolean, Description: "Hide particles")
                    ], "Apply an effect (Java)"),
                    new(["clear"],
                    [
                        optTargetArg,
                        new("effect", false, CommandArgType.Effect, Description: "Optional specific effect")
                    ], "Remove status effects")
                ]),

            new("enchant", "Enchants a player's held item", AllEngines,
                [
                    targetArg,
                    new("enchantment", true, CommandArgType.Enchantment, Description: "Enchantment ID"),
                    new("level", false, CommandArgType.Integer, Description: "Enchantment level")
                ]),

            new("kill", "Kills entities or players", AllEngines, [optTargetArg]),

            new("seed", "Displays the world seed", AllEngines, []),

            new("setworldspawn", "Sets the world spawn point", AllEngines, [optCoordsArg]),

            new("spawnpoint", "Sets the spawn point for a player", AllEngines, [optTargetArg, optCoordsArg]),

            new("title", "Displays screen titles to players", AllEngines,
                [],
                Routes:
                [
                    new(["clear"], [], "Clear active title"),
                    new(["reset"], [], "Reset title timings")
                ],
                Aliases: null),

            new("xp", "Adds, sets, or queries player experience", AllEngines,
                [],
                Routes:
                [
                    new(["add"], [targetArg, new("amount", true, CommandArgType.Integer, Description: "XP points or levels (e.g. 5L)")], "Add XP"),
                    new(["set"], [targetArg, new("amount", true, CommandArgType.Integer, Description: "XP amount")], "Set XP"),
                    new(["query"], [targetArg, new("kind", true, CommandArgType.Enum, ["levels", "points"], "Levels or points")], "Query XP")
                ],
                Aliases: ["experience"]),

            new("gamerule", "Sets or queries a game rule", JavaAndBedrock,
                [
                    new("rule", true, CommandArgType.Gamerule, Description: "Gamerule name"),
                    new("value", false, CommandArgType.Boolean, Description: "true/false or integer value")
                ]),

            new("fill", "Fills a region with a specified block", JavaAndBedrock,
                [
                    new("from", true, CommandArgType.Coordinates, Description: "Start x y z"),
                    new("to", true, CommandArgType.Coordinates, Description: "End x y z"),
                    new("block", true, CommandArgType.ItemOrBlock, Description: "Block ID")
                ]),

            new("setblock", "Changes a block at specified coordinates", JavaAndBedrock,
                [
                    coordsArg,
                    new("block", true, CommandArgType.ItemOrBlock, Description: "Block ID")
                ]),

            new("clone", "Copies blocks from one region to another", JavaAndBedrock,
                [
                    new("begin", true, CommandArgType.Coordinates, Description: "Source corner 1"),
                    new("end", true, CommandArgType.Coordinates, Description: "Source corner 2"),
                    new("destination", true, CommandArgType.Coordinates, Description: "Target corner")
                ]),

            new("summon", "Summons an entity", JavaAndBedrock,
                [
                    new("entity", true, CommandArgType.Text, Description: "Entity ID"),
                    optCoordsArg
                ]),

            new("scoreboard", "Manages scoreboard objectives and scores", JavaAndBedrock,
                [],
                Routes:
                [
                    new(["objectives", "list"], [], "List objectives"),
                    new(["objectives", "add"], [new("name", true, CommandArgType.Text), new("criteria", true, CommandArgType.Text)], "Create an objective"),
                    new(["objectives", "remove"], [new("name", true, CommandArgType.Text)], "Remove an objective"),
                    new(["objectives", "setdisplay"], [new("slot", true, CommandArgType.Enum, ["sidebar", "list", "belowname"]), new("objective", false, CommandArgType.Text)], "Set display slot"),
                    new(["players", "list"], [optTargetArg], "List tracked players"),
                    new(["players", "add"], [targetArg, new("objective", true, CommandArgType.Text), new("score", true, CommandArgType.Integer)], "Add score"),
                    new(["players", "set"], [targetArg, new("objective", true, CommandArgType.Text), new("score", true, CommandArgType.Integer)], "Set score"),
                    new(["players", "reset"], [targetArg, new("objective", false, CommandArgType.Text)], "Reset score")
                ]),

            new("tag", "Manages entity/player scoreboard tags", JavaAndBedrock,
                [
                    targetArg,
                    new("action", true, CommandArgType.Enum, ["add", "remove", "list"], "Tag action"),
                    new("name", false, CommandArgType.Text, Description: "Tag name")
                ]),

            new("tellraw", "Sends a JSON formatted message to players", JavaAndBedrock,
                [targetArg, new("rawJson", true, CommandArgType.Text, Description: "JSON text payload")]),

            new("playsound", "Plays a sound for players", AllEngines,
                [new("sound", true, CommandArgType.Text, Description: "Sound event ID"), optTargetArg]),

            new("stopsound", "Stops playing sounds for players", JavaAndBedrock,
                [targetArg, new("source", false, CommandArgType.Text, Description: "Sound source/name")]),

            new("particle", "Creates particles at a position", AllEngines,
                [new("effect", true, CommandArgType.Text, Description: "Particle ID"), optCoordsArg]),

            // Java + PocketMine commands
            new("ban", "Bans a player from the server", JavaAndPocketMine, [playerArg, reasonArg]),
            new("ban-ip", "Bans an IP address or player's IP", JavaAndPocketMine,
                [new("address|player", true, CommandArgType.Player, Description: "IP address or player"), reasonArg]),
            new("banlist", "Displays the list of banned players or IPs", JavaAndPocketMine,
                [new("type", false, CommandArgType.Enum, ["ips", "players"], "Ban list filter")]),
            new("pardon", "Unbans a player", JavaAndPocketMine, [playerArg], Aliases: ["unban"]),
            new("pardon-ip", "Unbans an IP address", JavaAndPocketMine,
                [new("address", true, CommandArgType.Text, Description: "IP address")]),

            new("whitelist", "Manages the server whitelist", JavaAndPocketMine,
                [],
                Routes:
                [
                    new(["on"], [], "Enable whitelist"),
                    new(["off"], [], "Disable whitelist"),
                    new(["list"], [], "List whitelisted players"),
                    new(["add"], [playerArg], "Add player to whitelist"),
                    new(["remove"], [playerArg], "Remove player from whitelist"),
                    new(["reload"], [], "Reload whitelist from disk")
                ]),

            new("save-all", "Saves the server world to disk", JavaAndPocketMine,
                [new("flush", false, CommandArgType.Enum, ["flush"], "Flush all chunks immediately")]),
            new("save-off", "Disables automatic world saving", JavaAndPocketMine, []),
            new("save-on", "Enables automatic world saving", JavaAndPocketMine, []),

            // Java-only commands
            new("advancement", "Grants or revokes player advancements", JavaOnly,
                [],
                Routes:
                [
                    new(["grant"], [targetArg, new("scope", true, CommandArgType.Enum, ["everything", "only", "from", "through", "until"])], "Grant advancements"),
                    new(["revoke"], [targetArg, new("scope", true, CommandArgType.Enum, ["everything", "only", "from", "through", "until"])], "Revoke advancements")
                ]),
            new("attribute", "Queries or modifies entity attributes", JavaOnly,
                [targetArg, new("attribute", true, CommandArgType.Text), new("action", true, CommandArgType.Enum, ["get", "base", "modifier"])]),
            new("bossbar", "Creates and modifies boss bars", JavaOnly,
                [],
                Routes:
                [
                    new(["list"], [], "List boss bars"),
                    new(["add"], [new("id", true, CommandArgType.Text), new("name", true, CommandArgType.Text)], "Create boss bar"),
                    new(["remove"], [new("id", true, CommandArgType.Text)], "Remove boss bar"),
                    new(["set"], [new("id", true, CommandArgType.Text), new("property", true, CommandArgType.Enum, ["name", "color", "style", "value", "max", "visible", "players"])], "Modify boss bar"),
                    new(["get"], [new("id", true, CommandArgType.Text), new("property", true, CommandArgType.Enum, ["value", "max", "visible", "players"])], "Query boss bar")
                ]),
            new("data", "Gets, merges, modifies, or removes block/entity/storage NBT", JavaOnly,
                [],
                Routes:
                [
                    new(["get"], [new("target", true, CommandArgType.Enum, ["entity", "block", "storage"]), new("path", false, CommandArgType.Text)], "Inspect NBT data"),
                    new(["merge"], [new("target", true, CommandArgType.Enum, ["entity", "block", "storage"]), new("nbt", true, CommandArgType.Text)], "Merge NBT data"),
                    new(["modify"], [new("target", true, CommandArgType.Enum, ["entity", "block", "storage"])], "Modify NBT data"),
                    new(["remove"], [new("target", true, CommandArgType.Enum, ["entity", "block", "storage"])], "Remove NBT tag")
                ]),
            new("datapack", "Controls loaded data packs", JavaOnly,
                [],
                Routes:
                [
                    new(["list"], [new("filter", false, CommandArgType.Enum, ["available", "enabled"])], "List data packs"),
                    new(["enable"], [new("name", true, CommandArgType.Text)], "Enable a data pack"),
                    new(["disable"], [new("name", true, CommandArgType.Text)], "Disable a data pack")
                ]),
            new("debug", "Starts or stops a debug profiling session", JavaOnly,
                [new("action", true, CommandArgType.Enum, ["start", "stop", "function"])]),
            new("execute", "Executes a command with modified context or conditions", JavaOnly,
                [new("subcommand", true, CommandArgType.Enum, ["as", "at", "if", "unless", "in", "positioned", "rotated", "facing", "align", "anchored", "store", "run"])]),
            new("forceload", "Forces chunks to remain loaded", JavaOnly,
                [],
                Routes:
                [
                    new(["add"], [new("from", true, CommandArgType.Coordinates)], "Force-load chunks"),
                    new(["remove"], [new("from", true, CommandArgType.Coordinates)], "Unforce-load chunks"),
                    new(["query"], [], "Query force-loaded chunks")
                ]),
            new("function", "Runs a data pack function", JavaOnly, [new("name", true, CommandArgType.Text)]),
            new("locate", "Locates the closest structure, biome, or POI", JavaOnly,
                [],
                Routes:
                [
                    new(["structure"], [new("structure", true, CommandArgType.Text)], "Locate structure"),
                    new(["biome"], [new("biome", true, CommandArgType.Text)], "Locate biome"),
                    new(["poi"], [new("poi", true, CommandArgType.Text)], "Locate point of interest")
                ]),
            new("loot", "Drops or gives loot from loot tables", JavaOnly,
                [new("target", true, CommandArgType.Enum, ["give", "insert", "spawn", "replace"])]),
            new("perf", "Captures performance metrics for 10 seconds", JavaOnly,
                [new("action", true, CommandArgType.Enum, ["start", "stop"])]),
            new("recipe", "Gives or takes crafting recipes", JavaOnly,
                [new("action", true, CommandArgType.Enum, ["give", "take"]), targetArg, new("recipe", true, CommandArgType.Text)]),
            new("reload", "Reloads loot tables, advancements, and data packs", JavaOnly, []),
            new("setidletimeout", "Sets minutes before idle players are kicked", JavaOnly,
                [new("minutes", true, CommandArgType.Integer)]),
            new("spectate", "Makes a player spectate an entity", JavaOnly, [optTargetArg, optPlayerArg]),
            new("spreadplayers", "Teleports entities randomly across an area", JavaOnly,
                [new("x", true, CommandArgType.Integer), new("z", true, CommandArgType.Integer), new("spreadDistance", true, CommandArgType.Integer), new("maxRange", true, CommandArgType.Integer), new("respectTeams", true, CommandArgType.Boolean), targetArg]),
            new("team", "Controls scoreboard teams", JavaOnly,
                [],
                Routes:
                [
                    new(["list"], [], "List teams"),
                    new(["add"], [new("team", true, CommandArgType.Text)], "Create team"),
                    new(["remove"], [new("team", true, CommandArgType.Text)], "Delete team"),
                    new(["join"], [new("team", true, CommandArgType.Text), optTargetArg], "Add members to team"),
                    new(["leave"], [targetArg], "Remove members from team")
                ]),
            new("tick", "Controls the server tick rate and freezing (1.20.3+)", JavaOnly,
                [],
                Routes:
                [
                    new(["query"], [], "Show current tick status"),
                    new(["rate"], [new("rate", true, CommandArgType.Integer)], "Set target TPS"),
                    new(["freeze"], [], "Freeze game ticks"),
                    new(["unfreeze"], [], "Resume game ticks"),
                    new(["step"], [new("ticks", false, CommandArgType.Integer)], "Step ticks while frozen"),
                    new(["sprint"], [new("ticks", true, CommandArgType.Integer)], "Sprint ticks")
                ]),
            new("trigger", "Modifies a trigger scoreboard objective", JavaOnly,
                [new("objective", true, CommandArgType.Text), new("action", false, CommandArgType.Enum, ["add", "set"])]),
            new("worldborder", "Manages the world border", JavaOnly,
                [],
                Routes:
                [
                    new(["get"], [], "Get current world border diameter"),
                    new(["set"], [new("distance", true, CommandArgType.Integer), new("time", false, CommandArgType.Integer)], "Set diameter"),
                    new(["add"], [new("distance", true, CommandArgType.Integer), new("time", false, CommandArgType.Integer)], "Expand or shrink border"),
                    new(["center"], [new("x", true, CommandArgType.Integer), new("z", true, CommandArgType.Integer)], "Set border center")
                ]),

            // Paper / Spigot / Plugin extras
            new("tps", "Displays server ticks per second", JavaOnly, [], PaperOrPluginOnly: true),
            new("plugins", "Lists installed plugins", JavaAndPocketMine, [], Aliases: ["pl"], PaperOrPluginOnly: true),
            new("version", "Displays server and software version", JavaAndPocketMine, [], Aliases: ["ver"], PaperOrPluginOnly: true),
            new("spark", "Spark profiler commands (if installed)", JavaOnly,
                [],
                Routes:
                [
                    new(["tps"], [], "Show TPS and CPU usage"),
                    new(["health"], [], "Show memory, disk, and GC health"),
                    new(["gc"], [], "Show garbage collector stats"),
                    new(["profiler"], [new("action", true, CommandArgType.Enum, ["start", "stop", "info"])], "Control profiler")
                ],
                PaperOrPluginOnly: true),

            // Bedrock-only commands
            new("allowlist", "Manages the Bedrock server allowlist", BedrockOnly,
                [],
                Routes:
                [
                    new(["on"], [], "Enable allowlist"),
                    new(["off"], [], "Disable allowlist"),
                    new(["list"], [], "List allowlisted players"),
                    new(["add"], [playerArg], "Add player to allowlist"),
                    new(["remove"], [playerArg], "Remove player from allowlist"),
                    new(["reload"], [], "Reload allowlist.json from disk")
                ]),
            new("save", "Controls live world backup snapshots on Bedrock", BedrockOnly,
                [],
                Routes:
                [
                    new(["hold"], [], "Prepare world for backup and pause writes"),
                    new(["query"], [], "Check snapshot readiness and list files"),
                    new(["resume"], [], "Resume normal world saving")
                ]),
            new("abilities", "Queries or sets player abilities", BedrockOnly,
                [playerArg, new("ability", false, CommandArgType.Enum, ["mayfly", "mute", "worldbuilder"]), new("value", false, CommandArgType.Boolean)]),
            new("alwaysday", "Locks or unlocks the day/night cycle", BedrockOnly,
                [new("lock", false, CommandArgType.Boolean)], Aliases: ["daylock"]),
            new("changesetting", "Modifies live Bedrock world settings", BedrockOnly,
                [],
                Routes:
                [
                    new(["allow-cheats"], [new("value", true, CommandArgType.Boolean)], "Enable or disable cheats"),
                    new(["difficulty"], [new("value", true, CommandArgType.Difficulty)], "Change world difficulty")
                ]),
            new("fog", "Manages player fog settings", BedrockOnly,
                [targetArg, new("mode", true, CommandArgType.Enum, ["push", "pop", "remove"])]),
            new("hud", "Hides or resets HUD elements for players", BedrockOnly,
                [targetArg, new("visibility", true, CommandArgType.Enum, ["hide", "reset"])]),
            new("immutableworld", "Sets whether the world is immutable", BedrockOnly,
                [new("value", false, CommandArgType.Boolean)]),
            new("inputpermission", "Queries or sets player input permissions", BedrockOnly,
                [],
                Routes:
                [
                    new(["query"], [targetArg, new("permission", true, CommandArgType.Enum, ["camera", "movement"])], "Query input permission"),
                    new(["set"], [targetArg, new("permission", true, CommandArgType.Enum, ["camera", "movement"]), new("state", true, CommandArgType.Enum, ["enabled", "disabled"])], "Set input permission")
                ]),
            new("mobevent", "Enables or disables Bedrock mob events", BedrockOnly,
                [new("event", true, CommandArgType.Enum, ["events_enabled", "minecraft:pillager_patrols_event", "minecraft:wandering_trader_event"]), new("value", false, CommandArgType.Boolean)]),
            new("permission", "Lists or reloads Bedrock permissions.json", BedrockOnly,
                [new("action", true, CommandArgType.Enum, ["list", "reload"])]),
            new("setmaxplayers", "Sets the live max player limit on Bedrock", BedrockOnly,
                [new("maxPlayers", true, CommandArgType.Integer)]),
            new("structure", "Saves, loads, or deletes structures", BedrockOnly,
                [new("action", true, CommandArgType.Enum, ["save", "load", "delete"]), new("name", true, CommandArgType.Text)]),
            new("tickingarea", "Adds, removes, or lists always-loaded areas", BedrockOnly,
                [],
                Routes:
                [
                    new(["list"], [], "List active ticking areas"),
                    new(["add"], [coordsArg, coordsArg, new("name", false, CommandArgType.Text)], "Add ticking area"),
                    new(["remove"], [new("name", true, CommandArgType.Text)], "Remove ticking area"),
                    new(["remove_all"], [], "Remove all ticking areas")
                ]),
            new("toggledownfall", "Toggles rain or snow", BedrockOnly, []),
            new("transfer", "Transfers a player to another server", BedrockOnly,
                [playerArg, new("server", true, CommandArgType.Text), new("port", false, CommandArgType.Integer)]),
            new("wsserver", "Connects to a WebSocket server", BedrockOnly,
                [new("serverUri", true, CommandArgType.Text)]),

            // PocketMine-only commands
            new("status", "Shows PocketMine server TPS, uptime, and memory", [EngineFamily.Pocketmine], []),
            new("gc", "Triggers PocketMine garbage collection", [EngineFamily.Pocketmine], []),
            new("dumpmemory", "Dumps PocketMine memory usage to disk", [EngineFamily.Pocketmine], []),
            new("timings", "Controls PocketMine timings profiling", [EngineFamily.Pocketmine],
                [new("action", true, CommandArgType.Enum, ["on", "off", "paste", "reset"])]),
            new("transferserver", "Transfers a player to another server", [EngineFamily.Pocketmine],
                [playerArg, new("address", true, CommandArgType.Text), new("port", false, CommandArgType.Integer)])
        ];
    }
}
