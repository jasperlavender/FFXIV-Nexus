using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.Shared.Security;

public sealed record PairingCode(string Code, DateTimeOffset Expires);
public enum PairOutcome { Ok, NoCode, Wrong, TooMany }

/// <summary>Short-lived pairing codes and per-device tokens. A code can only be created on the PC.</summary>
public sealed class Pairing(ConfigStore config, TimeProvider? clock = null)
{
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(3);
    public const int MaxAttempts = 5;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new();
    private PairingCode? _code;
    private int _attempts;

    public event Action<string>? Revoked;
    public event Action? CodeUsed;

    public PairingCode? Active
    {
        get { lock (_gate) return _code is { } c && c.Expires > _clock.GetUtcNow() ? c : null; }
    }

    public PairingCode NewCode()
    {
        lock (_gate)
        {
            _attempts = 0;
            return _code = new PairingCode(RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6"), _clock.GetUtcNow() + CodeLife);
        }
    }

    public void CancelCode() { lock (_gate) _code = null; }

    public (PairOutcome Outcome, string? Token) TryPair(string? code, string? deviceName)
    {
        lock (_gate)
        {
            if (_code is null || _code.Expires <= _clock.GetUtcNow()) { _code = null; return (PairOutcome.NoCode, null); }
            var given = SHA256.HashData(Encoding.UTF8.GetBytes(code ?? ""));
            var want = SHA256.HashData(Encoding.UTF8.GetBytes(_code.Code));
            if (!CryptographicOperations.FixedTimeEquals(given, want))
            {
                if (++_attempts < MaxAttempts) return (PairOutcome.Wrong, null);
                _code = null;
                Log.Warn("Pairing code cancelled after too many wrong tries.");
                return (PairOutcome.TooMany, null);
            }
            _code = null; // single use
        }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var name = Clean(deviceName);
        var now = _clock.GetUtcNow();
        config.Update(c => c.Devices.Add(new PairedDevice
        {
            Id = DeckPage.NewId(), Name = name, TokenHash = Hash(token), PairedAt = now, LastSeen = now,
        }));
        Log.Info($"Paired device \"{name}\".");
        CodeUsed?.Invoke();
        return (PairOutcome.Ok, token);
    }

    public PairedDevice? Authenticate(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128) return null;
        var hash = Encoding.ASCII.GetBytes(Hash(token));
        var match = config.Read(c =>
        {
            PairedDevice? found = null;
            foreach (var d in c.Devices)
                if (CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(d.TokenHash))) found = d;
            return found;
        });
        if (match is not null) Touch(match.Id);
        return match;
    }

    /// <summary>Saves "last seen" at most every ten minutes, to avoid constant disk writes.</summary>
    private void Touch(string id)
    {
        var now = _clock.GetUtcNow();
        if (_seen.TryGetValue(id, out var last) && now - last < TimeSpan.FromMinutes(10)) return;
        _seen[id] = now;
        config.Update(c => { if (c.Devices.Find(d => d.Id == id) is { } d) d.LastSeen = now; }, notify: false);
    }

    public bool Revoke(string id)
    {
        var removed = false;
        config.Update(c => removed = c.Devices.RemoveAll(d => d.Id == id) > 0);
        if (removed) { Log.Info("Removed a paired device."); Revoked?.Invoke(id); }
        return removed;
    }

    private static string Clean(string? name)
    {
        var s = new string((name ?? "").Where(ch => !char.IsControl(ch)).Take(40).ToArray()).Trim();
        return s.Length == 0 ? "Tablet" : s;
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
