using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager.PositioningV4.FiveVFive;
using CsBotManager.PositioningV4.GlobalRound;

namespace CsBotManager.PositioningV4.Communication;

/// <summary>
/// Barramento de comunicacao interna bot-to-bot estruturada (idempotente, deduplicada e rate-limited).
/// </summary>
public sealed class PositioningV4InternalCommBus
{
    public const int RateLimitMinTicksBetweenSameSenderAndType = 32;

    private readonly List<InternalCommMessage> _messages = new();
    private readonly Dictionary<string, int> _dedupeExpiryByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Origin, CommMessageType Type), int> _lastSentTick = new();

    public int DuplicateSuppressions { get; private set; }
    public int RateLimitBlocks { get; private set; }
    public IReadOnlyList<InternalCommMessage> SentMessages => _messages;

    public bool TryPublish(InternalCommMessage msg, out string reason)
    {
        if (msg == null || msg.ExpiryTick <= msg.Tick)
        {
            reason = "INVALID_COMM_MESSAGE";
            return false;
        }
        if (_dedupeExpiryByKey.TryGetValue(msg.DedupeKey, out int exp) && exp > msg.Tick)
        {
            DuplicateSuppressions++;
            reason = "DUPLICATE_MESSAGE_SUPPRESSED";
            return false;
        }
        var key = (msg.OriginSlot, msg.Type);
        if (_lastSentTick.TryGetValue(key, out int lastTick) && (msg.Tick - lastTick) < RateLimitMinTicksBetweenSameSenderAndType)
        {
            RateLimitBlocks++;
            reason = "COMM_RATE_LIMITED";
            return false;
        }

        _dedupeExpiryByKey[msg.DedupeKey] = msg.ExpiryTick;
        _lastSentTick[key] = msg.Tick;
        _messages.Add(msg);
        reason = "COMM_PUBLISHED";
        return true;
    }

    public IReadOnlyList<InternalCommMessage> GetActiveForTeam(FiveVFiveTeamSide team, int currentTick) =>
        _messages.Where(m => m.Team == team && m.ExpiryTick > currentTick)
                 .OrderByDescending(m => m.Priority)
                 .ThenBy(m => m.Tick)
                 .ToList();

    public void Reset()
    {
        _messages.Clear();
        _dedupeExpiryByKey.Clear();
        _lastSentTick.Clear();
    }
}
