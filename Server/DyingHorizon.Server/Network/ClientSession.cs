using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Protocol;

namespace DyingHorizon.Server.Network;

public struct CachedEntitySnapshot
{
    public float X;
    public float Y;
    public float Vx;
    public float Vy;
    public float AimRad;
    public float Hp;
    public byte Flags;
    public sbyte WeaponSlot;

    public bool IsDirtyComparedTo(in CachedEntitySnapshot current)
    {
        float dx = X - current.X;
        float dy = Y - current.Y;
        if ((dx * dx) + (dy * dy) > 0.0001f) return true; // > 0.01 tiles

        if (MathF.Abs(Vx - current.Vx) > 0.05f) return true;
        if (MathF.Abs(Vy - current.Vy) > 0.05f) return true;
        if (MathF.Abs(AimRad - current.AimRad) > 0.02f) return true;
        if (MathF.Abs(Hp - current.Hp) > 0.01f) return true;
        if (Flags != current.Flags) return true;
        if (WeaponSlot != current.WeaponSlot) return true;

        return false;
    }
}

// Mutated only by the simulation loop thread after admission.
public sealed class ClientSession
{
    private int _needsFullResync;

    public uint SessionId { get; }
    public IConnection Connection { get; }
    public DateTimeOffset ConnectedAtUtc { get; }

    public uint PlayerNetId { get; set; }
    public Entity PlayerEntity { get; set; } = Entity.None;
    public string DisplayName { get; set; } = "Survivor";
    public bool IsHandshaked { get; set; }
    public bool DisconnectRequested { get; set; }
    public uint LastProcessedInputSeq { get; set; }

    // Set when an outbound frame is dropped so InterestManager re-emits full Entered records on the next tick.
    public bool NeedsFullResync => Volatile.Read(ref _needsFullResync) != 0;

    public HashSet<uint> VisibleEntities { get; } = new(128);
    public Dictionary<uint, CachedEntitySnapshot> LastSentStates { get; } = new(128);

    public ClientSession(uint sessionId, IConnection connection)
    {
        SessionId = sessionId;
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        ConnectedAtUtc = DateTimeOffset.UtcNow;
    }

    public void MarkNeedsFullResync()
    {
        Interlocked.Exchange(ref _needsFullResync, 1);
    }

    public bool ConsumeNeedsFullResync()
    {
        return Interlocked.Exchange(ref _needsFullResync, 0) != 0;
    }
}
