using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using PocketMC.Application.Services.Players;

namespace PocketMC.Infrastructure.Instances;

/// <summary>Classifies only known list responses after a successful stdin dispatch attempt.
/// Minecraft's plain-text console provides no request IDs: when manual and automatic
/// requests overlap, both responses stay visible rather than guessing their origin.</summary>
internal sealed class ConsolePollClassifier(PlayerListParser parser)
{
    private static readonly Regex LogPrefix = new(
        @"^(?:\[[^\]\r\n]+\]\s*)+(?::\s*)?", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private readonly object _gate = new();
    private readonly Queue<(bool IsPoll, long Sent)> _pending = new();
    private int _remaining;
    private bool _continuationIsPoll;
    private PlayerListContinuationStyle _style;
    private bool _uncertain;
    private bool _hideTrailingBedrockBlank;

    public void RecordCommand(string command, bool isPoll)
    {
        if (!IsListCommand(command)) return;
        lock (_gate)
        {
            CheckExpiry();
            if (_uncertain) return;
            if (_pending.Count >= 256) { MarkUncertain(); return; }
            if (_pending.Count != 0 && (!isPoll || _pending.Any(item => !item.IsPoll)))
            {
                int count = _pending.Count;
                for (int i = 0; i < count; i++)
                {
                    var item = _pending.Dequeue();
                    _pending.Enqueue((false, item.Sent));
                }
                isPoll = false;
            }
            if (!isPoll) { _continuationIsPoll = false; _hideTrailingBedrockBlank = false; }
            _pending.Enqueue((isPoll, Environment.TickCount64));
        }
    }

    public bool Classify(string line, string serverType)
    {
        lock (_gate)
        {
            CheckExpiry();
            if (_uncertain) return false;
            bool bedrock = serverType.StartsWith("Bedrock", StringComparison.OrdinalIgnoreCase);
            // BDS emits one bare blank line after its list response. Mark it only
            // when the immediately preceding complete response was an automatic poll.
            bool trailingBlank = _hideTrailingBedrockBlank;
            _hideTrailingBedrockBlank = false;
            if (bedrock && trailingBlank && string.IsNullOrWhiteSpace(line)) return true;
            // Strip known bracketed logging tags, not chat/plugin message prefixes.
            string payload;
            try { payload = LogPrefix.Replace(line.Trim(), string.Empty).Trim(); }
            catch (RegexMatchTimeoutException) { MarkUncertain(); return false; }
            if (payload.StartsWith("Command output |", StringComparison.OrdinalIgnoreCase))
                payload = payload["Command output |".Length..].Trim();
            if (_remaining > 0)
            {
                if (parser.TryParseContinuationLine(line, _style, out string name) &&
                    IsUnambiguousContinuation(payload, name))
                {
                    _remaining--;
                    _hideTrailingBedrockBlank = bedrock && _remaining == 0 && _continuationIsPoll;
                    return _continuationIsPoll;
                }
                _remaining = 0;
            }
            if (!payload.StartsWith("There are ", StringComparison.OrdinalIgnoreCase) &&
                !payload.StartsWith("Players connected (", StringComparison.OrdinalIgnoreCase) &&
                !payload.StartsWith("Online players (", StringComparison.OrdinalIgnoreCase)) return false;
            var response = parser.ParseLine(payload, serverType);
            if (response == null || _pending.Count == 0) return false;
            bool isPoll = _pending.Dequeue().IsPoll;
            if (!response.IsComplete)
            {
                _remaining = response.OnlinePlayerCount;
                _style = response.ContinuationStyle;
                _continuationIsPoll = isPoll;
            }
            _hideTrailingBedrockBlank = bedrock && isPoll && response.IsComplete;
            return isPoll;
        }
    }

    internal static bool IsListCommand(string command)
    {
        string verb = command.Trim().TrimStart('/').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return verb.Equals("list", StringComparison.OrdinalIgnoreCase) || verb.EndsWith(":list", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsUnambiguousContinuation(string payload, string name)
    {
        if (_style == PlayerListContinuationStyle.JavaDashedNames)
            return payload.StartsWith("- ", StringComparison.Ordinal) && name.Length <= 16 &&
                   name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
        // BDS bare multiline player names are not tagged. Do not hide sentences or
        // arbitrary diagnostics just because the permissive player parser accepts them.
        return payload.Equals(name, StringComparison.Ordinal) && name.Length <= 16 &&
               name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    public void MarkUncertain()
    {
        lock (_gate)
        {
            _uncertain = true;
            _pending.Clear();
            _hideTrailingBedrockBlank = false;
            _remaining = 0;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _pending.Clear();
            _hideTrailingBedrockBlank = false;
            _remaining = 0;
            _uncertain = false;
        }
    }

    private void CheckExpiry()
    {
        if (_pending.TryPeek(out var oldest) && Environment.TickCount64 - oldest.Sent > 30_000)
            MarkUncertain();
    }
}
