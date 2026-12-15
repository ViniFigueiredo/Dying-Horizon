using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.Protocol
{
    public struct C2S_Hello
    {
        public ushort ProtocolVersion;
        public string PlayerName;
    }

    public struct C2S_Input
    {
        public uint InputSeq;
        public uint ClientTick;
        public float MoveX;
        public float MoveY;
        public float AimX;
        public float AimY;
        public byte ActionFlags;
        public sbyte WeaponSlot;
        public byte QuickUseSlot;
    }

    public struct C2S_Ping
    {
        public long ClientTimestampMs;
    }

    public struct C2S_Disconnect
    {
        public byte Reason;
    }

    public struct S2C_Welcome
    {
        public ushort ProtocolVersion;
        public uint PlayerNetId;
        public int WorldSeed;
        public ushort ChunksX;
        public ushort ChunksY;
        public byte ChunkSize;
        public byte TickRateHz;
        public uint ServerTick;
        public float SpawnX;
        public float SpawnY;
    }

    public struct LocalPlayerVitalsDto
    {
        public float Health;
        public float MaxHealth;
        public float Hunger;
        public float Thirst;
        public float Radiation;
        public float Stamina;
        public byte StatusFlags;
        public byte Bandages;
        public byte Medkits;
        public byte Rations;
        public byte WaterBottles;
        public byte AntiRads;
        public int Resources;
        public int TargetResources;
        public byte RunState;
        public sbyte ActiveWeaponSlot;
        public ushort CurrentAmmo;
        public ushort ReserveAmmo;
        public float FireCooldown;
        public ushort UnlockedWeaponsMask;
    }

    public struct EntitySpawnRecord
    {
        public uint NetId;
        public byte Kind;
        public byte SubType;
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float AimRad;
        public float Hp;
        public float MaxHp;
        public byte Flags;
        public sbyte WeaponSlot;
        public string Label;
    }

    public struct EntityStateRecord
    {
        public uint NetId;
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float AimRad;
        public float Hp;
        public byte Flags;
        public sbyte WeaponSlot;
    }

    public struct S2C_WorldSnapshot
    {
        public uint ServerTick;
        public uint LastProcessedInputSeq;
        public ushort OnlinePlayerCount;
        public float WorldTimeOfDay;
        public LocalPlayerVitalsDto LocalVitals;
        public EntitySpawnRecord[] Entered;
        public EntityStateRecord[] Updated;
        public uint[] ExitedNetIds;
    }

    public struct S2C_CombatEvents
    {
        public uint ServerTick;
        public CombatEvent[] Events;
    }

    public struct S2C_Pong
    {
        public long ClientTimestampMs;
        public long ServerTimestampMs;
        public uint ServerTick;
    }

    public struct S2C_ServerNotice
    {
        public byte Severity;
        public string Message;
    }

    public static class ProtocolCodec
    {
        public static bool TryPeekPacketType(ReadOnlyMemory<byte> payload, out PacketType type)
        {
            if (payload.Length < 1)
            {
                type = PacketType.None;
                return false;
            }

            type = (PacketType)payload.Span[0];
            return true;
        }

        public static void WriteHello(PacketWriter writer, in C2S_Hello msg)
        {
            writer.WriteByte((byte)PacketType.C2S_Hello);
            writer.WriteUInt16(msg.ProtocolVersion);
            writer.WriteUtf8BytePrefixed(msg.PlayerName, ProtocolConstants.MaxPlayerNameBytes);
        }

        public static bool TryReadHello(ref PacketReader reader, out C2S_Hello msg)
        {
            msg = default;
            if (!reader.TryReadByte(out byte opcode) || opcode != (byte)PacketType.C2S_Hello)
            {
                return false;
            }

            if (!reader.TryReadUInt16(out ushort version)) return false;
            if (!reader.TryReadUtf8BytePrefixed(ProtocolConstants.MaxPlayerNameBytes, out string name)) return false;

            msg = new C2S_Hello
            {
                ProtocolVersion = version,
                PlayerName = name
            };
            return true;
        }

        public static void WriteInput(PacketWriter writer, in C2S_Input msg)
        {
            writer.WriteByte((byte)PacketType.C2S_Input);
            writer.WriteUInt32(msg.InputSeq);
            writer.WriteUInt32(msg.ClientTick);
            writer.WriteSingle(msg.MoveX);
            writer.WriteSingle(msg.MoveY);
            writer.WriteSingle(msg.AimX);
            writer.WriteSingle(msg.AimY);
            writer.WriteByte(msg.ActionFlags);
            writer.WriteSByte(msg.WeaponSlot);
            writer.WriteByte(msg.QuickUseSlot);
        }

        public static bool TryReadInput(ref PacketReader reader, out C2S_Input msg)
        {
            msg = default;
            if (!reader.TryReadByte(out byte opcode) || opcode != (byte)PacketType.C2S_Input)
            {
                return false;
            }

            if (!reader.TryReadUInt32(out uint seq)) return false;
            if (!reader.TryReadUInt32(out uint clientTick)) return false;
            if (!reader.TryReadFiniteSingle(out float mx)) return false;
            if (!reader.TryReadFiniteSingle(out float my)) return false;
            if (!reader.TryReadFiniteSingle(out float ax)) return false;
            if (!reader.TryReadFiniteSingle(out float ay)) return false;
            if (!reader.TryReadByte(out byte flags)) return false;
            if (!reader.TryReadSByte(out sbyte slot)) return false;
            if (!reader.TryReadByte(out byte quickUse)) return false;

            msg = new C2S_Input
            {
                InputSeq = seq,
                ClientTick = clientTick,
                MoveX = mx,
                MoveY = my,
                AimX = ax,
                AimY = ay,
                ActionFlags = flags,
                WeaponSlot = slot,
                QuickUseSlot = quickUse
            };
            return true;
        }

        public static void WritePing(PacketWriter writer, in C2S_Ping msg)
        {
            writer.WriteByte((byte)PacketType.C2S_Ping);
            writer.WriteInt64(msg.ClientTimestampMs);
        }

        public static bool TryReadPing(ref PacketReader reader, out C2S_Ping msg)
        {
            msg = default;
            if (!reader.TryReadByte(out byte opcode) || opcode != (byte)PacketType.C2S_Ping)
            {
                return false;
            }

            if (!reader.TryReadInt64(out long ts)) return false;
            msg = new C2S_Ping { ClientTimestampMs = ts };
            return true;
        }

        public static void WriteDisconnect(PacketWriter writer, in C2S_Disconnect msg)
        {
            writer.WriteByte((byte)PacketType.C2S_Disconnect);
            writer.WriteByte(msg.Reason);
        }

        public static bool TryReadDisconnect(ref PacketReader reader, out C2S_Disconnect msg)
        {
            msg = default;
            if (!reader.TryReadByte(out byte opcode) || opcode != (byte)PacketType.C2S_Disconnect)
            {
                return false;
            }

            if (!reader.TryReadByte(out byte reason)) return false;
            msg = new C2S_Disconnect { Reason = reason };
            return true;
        }

        public static void WriteWelcome(PacketWriter writer, in S2C_Welcome msg)
        {
            writer.WriteByte((byte)PacketType.S2C_Welcome);
            writer.WriteUInt16(msg.ProtocolVersion);
            writer.WriteUInt32(msg.PlayerNetId);
            writer.WriteInt32(msg.WorldSeed);
            writer.WriteUInt16(msg.ChunksX);
            writer.WriteUInt16(msg.ChunksY);
            writer.WriteByte(msg.ChunkSize);
            writer.WriteByte(msg.TickRateHz);
            writer.WriteUInt32(msg.ServerTick);
            writer.WriteSingle(msg.SpawnX);
            writer.WriteSingle(msg.SpawnY);
        }

        public static bool TryReadWelcome(ref PacketReader reader, out S2C_Welcome msg)
        {
            msg = default;
            if (!reader.TryReadByte(out byte opcode) || opcode != (byte)PacketType.S2C_Welcome)
            {
                return false;
            }

            if (!reader.TryReadUInt16(out ushort proto)) return false;
            if (!reader.TryReadUInt32(out uint playerNetId)) return false;
            if (!reader.TryReadInt32(out int seed)) return false;
            if (!reader.TryReadUInt16(out ushort cx)) return false;
            if (!reader.TryReadUInt16(out ushort cy)) return false;
            if (!reader.TryReadByte(out byte chunkSize)) return false;
            if (!reader.TryReadByte(out byte tickHz)) return false;
            if (!reader.TryReadUInt32(out uint serverTick)) return false;
            if (!reader.TryReadFiniteSingle(out float sx)) return false;
            if (!reader.TryReadFiniteSingle(out float sy)) return false;

            msg = new S2C_Welcome
            {
                ProtocolVersion = proto,
                PlayerNetId = playerNetId,
                WorldSeed = seed,
                ChunksX = cx,
                ChunksY = cy,
                ChunkSize = chunkSize,
                TickRateHz = tickHz,
                ServerTick = serverTick,
                SpawnX = sx,
                SpawnY = sy
            };
            return true;
        }

        public static void WriteWorldSnapshot(PacketWriter writer, in S2C_WorldSnapshot msg)
        {
            EntitySpawnRecord[] entered = msg.Entered ?? Array.Empty<EntitySpawnRecord>();
            EntityStateRecord[] updated = msg.Updated ?? Array.Empty<EntityStateRecord>();
            uint[] exited = msg.ExitedNetIds ?? Array.Empty<uint>();

            WriteWorldSnapshotHeaderAndVitals(
                writer,
                msg.ServerTick,
                msg.LastProcessedInputSeq,
                msg.OnlinePlayerCount,
                msg.WorldTimeOfDay,
                in msg.LocalVitals);

            int enteredCount = entered.Length <= ProtocolConstants.MaxSnapshotEntities ? entered.Length : ProtocolConstants.MaxSnapshotEntities;
            writer.WriteUInt16((ushort)enteredCount);
            for (int i = 0; i < enteredCount; i++)
            {
                WriteEntitySpawnRecord(writer, in entered[i]);
            }

            int updatedCount = updated.Length <= ProtocolConstants.MaxSnapshotEntities ? updated.Length : ProtocolConstants.MaxSnapshotEntities;
            writer.WriteUInt16((ushort)updatedCount);
            for (int i = 0; i < updatedCount; i++)
            {
                WriteEntityStateRecord(writer, in updated[i]);
            }

            int exitedCount = exited.Length <= ProtocolConstants.MaxSnapshotEntities ? exited.Length : ProtocolConstants.MaxSnapshotEntities;
            writer.WriteUInt16((ushort)exitedCount);
            for (int i = 0; i < exitedCount; i++)
            {
                writer.WriteUInt32(exited[i]);
            }
        }

        public static void WriteWorldSnapshot(
            PacketWriter writer,
            uint serverTick,
            uint lastProcessedInputSeq,
            ushort onlinePlayerCount,
            float worldTimeOfDay,
            in LocalPlayerVitalsDto localVitals,
            IReadOnlyList<EntitySpawnRecord> entered,
            IReadOnlyList<EntityStateRecord> updated,
            IReadOnlyList<uint> exited)
        {
            WriteWorldSnapshotHeaderAndVitals(
                writer,
                serverTick,
                lastProcessedInputSeq,
                onlinePlayerCount,
                worldTimeOfDay,
                in localVitals);

            int enteredCount = entered != null ? System.Math.Min(entered.Count, ProtocolConstants.MaxSnapshotEntities) : 0;
            writer.WriteUInt16((ushort)enteredCount);
            for (int i = 0; i < enteredCount; i++)
            {
                EntitySpawnRecord rec = entered[i];
                WriteEntitySpawnRecord(writer, in rec);
            }

            int updatedCount = updated != null ? System.Math.Min(updated.Count, ProtocolConstants.MaxSnapshotEntities) : 0;
            writer.WriteUInt16((ushort)updatedCount);
            for (int i = 0; i < updatedCount; i++)
            {
                EntityStateRecord rec = updated[i];
                WriteEntityStateRecord(writer, in rec);
            }

            int exitedCount = exited != null ? System.Math.Min(exited.Count, ProtocolConstants.MaxSnapshotEntities) : 0;
            writer.WriteUInt16((ushort)exitedCount);
            for (int i = 0; i < exitedCount; i++)
            {
                writer.WriteUInt32(exited[i]);
            }
        }

        public static void WriteWorldSnapshot(
            PacketWriter writer,
            uint serverTick,
            uint lastProcessedInputSeq,
            ushort onlinePlayerCount,
            in LocalPlayerVitalsDto localVitals,
            IReadOnlyList<EntitySpawnRecord> entered,
            IReadOnlyList<EntityStateRecord> updated,
            IReadOnlyList<uint> exited)
        {
            WriteWorldSnapshot(
                writer,
                serverTick,
                lastProcessedInputSeq,
                onlinePlayerCount,
                EcsWorld.InitialWorldTimeOfDay,
                in localVitals,
                entered,
                updated,
                exited);
        }

        public static bool TryReadWorldSnapshot(ref PacketReader reader, out S2C_WorldSnapshot msg)
        {
            msg = default;
            if (!reader.TryReadByte(out byte opcode) || opcode != (byte)PacketType.S2C_WorldSnapshot)
            {
                return false;
            }

            if (!reader.TryReadUInt32(out uint serverTick)) return false;
            if (!reader.TryReadUInt32(out uint lastSeq)) return false;
            if (!reader.TryReadUInt16(out ushort onlinePlayers)) return false;
            if (!reader.TryReadFiniteSingle(out float worldTimeOfDay)) return false;

            LocalPlayerVitalsDto vitals;
            if (!reader.TryReadFiniteSingle(out vitals.Health)) return false;
            if (!reader.TryReadFiniteSingle(out vitals.MaxHealth)) return false;
            if (!reader.TryReadFiniteSingle(out vitals.Hunger)) return false;
            if (!reader.TryReadFiniteSingle(out vitals.Thirst)) return false;
            if (!reader.TryReadFiniteSingle(out vitals.Radiation)) return false;
            if (!reader.TryReadFiniteSingle(out vitals.Stamina)) return false;
            if (!reader.TryReadByte(out vitals.StatusFlags)) return false;
            if (!reader.TryReadByte(out vitals.Bandages)) return false;
            if (!reader.TryReadByte(out vitals.Medkits)) return false;
            if (!reader.TryReadByte(out vitals.Rations)) return false;
            if (!reader.TryReadByte(out vitals.WaterBottles)) return false;
            if (!reader.TryReadByte(out vitals.AntiRads)) return false;
            if (!reader.TryReadInt32(out vitals.Resources)) return false;
            if (!reader.TryReadInt32(out vitals.TargetResources)) return false;
            if (!reader.TryReadByte(out vitals.RunState)) return false;
            if (!reader.TryReadSByte(out vitals.ActiveWeaponSlot)) return false;
            if (!reader.TryReadUInt16(out vitals.CurrentAmmo)) return false;
            if (!reader.TryReadUInt16(out vitals.ReserveAmmo)) return false;
            if (!reader.TryReadFiniteSingle(out vitals.FireCooldown)) return false;
            if (!reader.TryReadUInt16(out vitals.UnlockedWeaponsMask)) return false;

            if (!reader.TryReadUInt16(out ushort enteredCount) || enteredCount > ProtocolConstants.MaxSnapshotEntities)
            {
                return false;
            }

            EntitySpawnRecord[] entered = enteredCount == 0
                ? Array.Empty<EntitySpawnRecord>()
                : new EntitySpawnRecord[enteredCount];

            for (int i = 0; i < enteredCount; i++)
            {
                if (!TryReadEntitySpawnRecord(ref reader, out entered[i]))
                {
                    return false;
                }
            }

            if (!reader.TryReadUInt16(out ushort updatedCount) || updatedCount > ProtocolConstants.MaxSnapshotEntities)
            {
                return false;
            }

            EntityStateRecord[] updated = updatedCount == 0
                ? Array.Empty<EntityStateRecord>()
                : new EntityStateRecord[updatedCount];

            for (int i = 0; i < updatedCount; i++)
            {
                if (!TryReadEntityStateRecord(ref reader, out updated[i]))
                {
                    return false;
                }
            }

            if (!reader.TryReadUInt16(out ushort exitedCount) || exitedCount > ProtocolConstants.MaxSnapshotEntities)
            {
                return false;
            }

            if (reader.Remaining < exitedCount * 4)
            {
                return false;
            }

            uint[] exited = exitedCount == 0 ? Array.Empty<uint>() : new uint[exitedCount];
            for (int i = 0; i < exitedCount; i++)
            {
                if (!reader.TryReadUInt32(out exited[i]))
                {
                    return false;
                }
            }

            msg = new S2C_WorldSnapshot
            {
                ServerTick = serverTick,
                LastProcessedInputSeq = lastSeq,
                OnlinePlayerCount = onlinePlayers,
                WorldTimeOfDay = worldTimeOfDay,
                LocalVitals = vitals,
                Entered = entered,
                Updated = updated,
                ExitedNetIds = exited
            };
            return true;
        }

        public static void WriteCombatEvents(PacketWriter writer, in S2C_CombatEvents msg)
        {
            CombatEvent[] events = msg.Events ?? Array.Empty<CombatEvent>();
            int count = events.Length <= ProtocolConstants.MaxCombatEventsPerPacket
                ? events.Length
                : ProtocolConstants.MaxCombatEventsPerPacket;

            writer.WriteByte((byte)PacketType.S2C_CombatEvents);
            writer.WriteUInt32(msg.ServerTick);
            writer.WriteByte((byte)count);

            for (int i = 0; i < count; i++)
            {
                WriteCombatEvent(writer, in events[i]);
            }
        }

        public static void WriteCombatEvents(PacketWriter writer, uint serverTick, IReadOnlyList<CombatEvent> events)
        {
            int count = events != null ? System.Math.Min(events.Count, ProtocolConstants.MaxCombatEventsPerPacket) : 0;
            writer.WriteByte((byte)PacketType.S2C_CombatEvents);
            writer.WriteUInt32(serverTick);
            writer.WriteByte((byte)count);

            for (int i = 0; i < count; i++)
            {
                CombatEvent ev = events[i];
                WriteCombatEvent(writer, in ev);
            }
        }

        public static bool TryReadCombatEvents(ref PacketReader reader, out S2C_CombatEvents msg)
        {
            msg = default;
            if (!reader.TryReadByte(out byte opcode) || opcode != (byte)PacketType.S2C_CombatEvents)
            {
                return false;
            }

            if (!reader.TryReadUInt32(out uint serverTick)) return false;
            if (!reader.TryReadByte(out byte count)) return false;

            // Each CombatEvent is 28 bytes on wire (1 + 4 + 4 + 4 + 4 + 4 + 4 + 1 + 2).
            if (reader.Remaining < count * 28)
            {
                return false;
            }

            CombatEvent[] events = count == 0 ? Array.Empty<CombatEvent>() : new CombatEvent[count];
            for (int i = 0; i < count; i++)
            {
                if (!reader.TryReadByte(out byte type)) return false;
                if (!reader.TryReadUInt32(out uint src)) return false;
                if (!reader.TryReadUInt32(out uint tgt)) return false;
                if (!reader.TryReadFiniteSingle(out float x)) return false;
                if (!reader.TryReadFiniteSingle(out float y)) return false;
                if (!reader.TryReadFiniteSingle(out float dx)) return false;
                if (!reader.TryReadFiniteSingle(out float dy)) return false;
                if (!reader.TryReadByte(out byte subType)) return false;
                if (!reader.TryReadInt16(out short val)) return false;

                events[i] = new CombatEvent
                {
                    Type = (CombatEventType)type,
                    SourceNetId = src,
                    TargetNetId = tgt,
                    Position = new Vec2(x, y),
                    Direction = new Vec2(dx, dy),
                    SubType = subType,
                    Value = val
                };
            }

            msg = new S2C_CombatEvents
            {
                ServerTick = serverTick,
                Events = events
            };
            return true;
        }

        public static void WritePong(PacketWriter writer, in S2C_Pong msg)
        {
            writer.WriteByte((byte)PacketType.S2C_Pong);
            writer.WriteInt64(msg.ClientTimestampMs);
            writer.WriteInt64(msg.ServerTimestampMs);
            writer.WriteUInt32(msg.ServerTick);
        }

        public static bool TryReadPong(ref PacketReader reader, out S2C_Pong msg)
        {
            msg = default;
            if (!reader.TryReadByte(out byte opcode) || opcode != (byte)PacketType.S2C_Pong)
            {
                return false;
            }

            if (!reader.TryReadInt64(out long clientTs)) return false;
            if (!reader.TryReadInt64(out long serverTs)) return false;
            if (!reader.TryReadUInt32(out uint serverTick)) return false;

            msg = new S2C_Pong
            {
                ClientTimestampMs = clientTs,
                ServerTimestampMs = serverTs,
                ServerTick = serverTick
            };
            return true;
        }

        public static void WriteServerNotice(PacketWriter writer, in S2C_ServerNotice msg)
        {
            writer.WriteByte((byte)PacketType.S2C_ServerNotice);
            writer.WriteByte(msg.Severity);
            writer.WriteUtf8UInt16Prefixed(msg.Message, ProtocolConstants.MaxServerNoticeBytes);
        }

        public static bool TryReadServerNotice(ref PacketReader reader, out S2C_ServerNotice msg)
        {
            msg = default;
            if (!reader.TryReadByte(out byte opcode) || opcode != (byte)PacketType.S2C_ServerNotice)
            {
                return false;
            }

            if (!reader.TryReadByte(out byte severity)) return false;
            if (!reader.TryReadUtf8UInt16Prefixed(ProtocolConstants.MaxServerNoticeBytes, out string text)) return false;

            msg = new S2C_ServerNotice
            {
                Severity = severity,
                Message = text
            };
            return true;
        }

        private static void WriteWorldSnapshotHeaderAndVitals(
            PacketWriter writer,
            uint serverTick,
            uint lastProcessedInputSeq,
            ushort onlinePlayerCount,
            float worldTimeOfDay,
            in LocalPlayerVitalsDto v)
        {
            writer.WriteByte((byte)PacketType.S2C_WorldSnapshot);
            writer.WriteUInt32(serverTick);
            writer.WriteUInt32(lastProcessedInputSeq);
            writer.WriteUInt16(onlinePlayerCount);
            writer.WriteSingle(worldTimeOfDay);

            writer.WriteSingle(v.Health);
            writer.WriteSingle(v.MaxHealth);
            writer.WriteSingle(v.Hunger);
            writer.WriteSingle(v.Thirst);
            writer.WriteSingle(v.Radiation);
            writer.WriteSingle(v.Stamina);
            writer.WriteByte(v.StatusFlags);
            writer.WriteByte(v.Bandages);
            writer.WriteByte(v.Medkits);
            writer.WriteByte(v.Rations);
            writer.WriteByte(v.WaterBottles);
            writer.WriteByte(v.AntiRads);
            writer.WriteInt32(v.Resources);
            writer.WriteInt32(v.TargetResources);
            writer.WriteByte(v.RunState);
            writer.WriteSByte(v.ActiveWeaponSlot);
            writer.WriteUInt16(v.CurrentAmmo);
            writer.WriteUInt16(v.ReserveAmmo);
            writer.WriteSingle(v.FireCooldown);
            writer.WriteUInt16(v.UnlockedWeaponsMask);
        }

        private static void WriteEntitySpawnRecord(PacketWriter writer, in EntitySpawnRecord r)
        {
            writer.WriteUInt32(r.NetId);
            writer.WriteByte(r.Kind);
            writer.WriteByte(r.SubType);
            writer.WriteSingle(r.X);
            writer.WriteSingle(r.Y);
            writer.WriteSingle(r.Vx);
            writer.WriteSingle(r.Vy);
            writer.WriteSingle(r.AimRad);
            writer.WriteSingle(r.Hp);
            writer.WriteSingle(r.MaxHp);
            writer.WriteByte(r.Flags);
            writer.WriteSByte(r.WeaponSlot);
            writer.WriteUtf8BytePrefixed(r.Label, ProtocolConstants.MaxEntityLabelBytes);
        }

        private static bool TryReadEntitySpawnRecord(ref PacketReader reader, out EntitySpawnRecord r)
        {
            r = default;
            if (!reader.TryReadUInt32(out r.NetId)) return false;
            if (!reader.TryReadByte(out r.Kind)) return false;
            if (!reader.TryReadByte(out r.SubType)) return false;
            if (!reader.TryReadFiniteSingle(out r.X)) return false;
            if (!reader.TryReadFiniteSingle(out r.Y)) return false;
            if (!reader.TryReadFiniteSingle(out r.Vx)) return false;
            if (!reader.TryReadFiniteSingle(out r.Vy)) return false;
            if (!reader.TryReadFiniteSingle(out r.AimRad)) return false;
            if (!reader.TryReadFiniteSingle(out r.Hp)) return false;
            if (!reader.TryReadFiniteSingle(out r.MaxHp)) return false;
            if (!reader.TryReadByte(out r.Flags)) return false;
            if (!reader.TryReadSByte(out r.WeaponSlot)) return false;
            if (!reader.TryReadUtf8BytePrefixed(ProtocolConstants.MaxEntityLabelBytes, out r.Label)) return false;
            return true;
        }

        private static void WriteEntityStateRecord(PacketWriter writer, in EntityStateRecord r)
        {
            writer.WriteUInt32(r.NetId);
            writer.WriteSingle(r.X);
            writer.WriteSingle(r.Y);
            writer.WriteSingle(r.Vx);
            writer.WriteSingle(r.Vy);
            writer.WriteSingle(r.AimRad);
            writer.WriteSingle(r.Hp);
            writer.WriteByte(r.Flags);
            writer.WriteSByte(r.WeaponSlot);
        }

        private static bool TryReadEntityStateRecord(ref PacketReader reader, out EntityStateRecord r)
        {
            r = default;
            if (!reader.TryReadUInt32(out r.NetId)) return false;
            if (!reader.TryReadFiniteSingle(out r.X)) return false;
            if (!reader.TryReadFiniteSingle(out r.Y)) return false;
            if (!reader.TryReadFiniteSingle(out r.Vx)) return false;
            if (!reader.TryReadFiniteSingle(out r.Vy)) return false;
            if (!reader.TryReadFiniteSingle(out r.AimRad)) return false;
            if (!reader.TryReadFiniteSingle(out r.Hp)) return false;
            if (!reader.TryReadByte(out r.Flags)) return false;
            if (!reader.TryReadSByte(out r.WeaponSlot)) return false;
            return true;
        }

        private static void WriteCombatEvent(PacketWriter writer, in CombatEvent ev)
        {
            writer.WriteByte((byte)ev.Type);
            writer.WriteUInt32(ev.SourceNetId);
            writer.WriteUInt32(ev.TargetNetId);
            writer.WriteSingle(ev.Position.X);
            writer.WriteSingle(ev.Position.Y);
            writer.WriteSingle(ev.Direction.X);
            writer.WriteSingle(ev.Direction.Y);
            writer.WriteByte(ev.SubType);
            writer.WriteInt16(ev.Value);
        }
    }
}
