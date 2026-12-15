using System;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;
using Xunit;

namespace DyingHorizon.Shared.Tests
{
    public sealed class ProtocolCodecTests
    {
        [Fact]
        public void AllC2SAndS2CMessages_ProtocolV2_RoundTripExactly()
        {
            Assert.Equal(2, ProtocolConstants.ProtocolVersion);
            var writer = new PacketWriter();

            var helloIn = new C2S_Hello
            {
                ProtocolVersion = ProtocolConstants.ProtocolVersion,
                PlayerName = "Survivor_BR_01"
            };
            writer.Reset();
            ProtocolCodec.WriteHello(writer, in helloIn);
            Assert.True(ProtocolCodec.TryPeekPacketType(writer.AsMemory(), out PacketType t1));
            Assert.Equal(PacketType.C2S_Hello, t1);
            var r1 = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadHello(ref r1, out C2S_Hello helloOut));
            Assert.Equal(helloIn.ProtocolVersion, helloOut.ProtocolVersion);
            Assert.Equal(helloIn.PlayerName, helloOut.PlayerName);
            Assert.Equal(0, r1.Remaining);

            var inputIn = new C2S_Input
            {
                InputSeq = 42u,
                ClientTick = 1234u,
                MoveX = 0.7071f,
                MoveY = -0.7071f,
                AimX = -0.5f,
                AimY = 0.866f,
                ActionFlags = ActionFlags.Fire | ActionFlags.Interact | ActionFlags.Sprint,
                WeaponSlot = 3,
                QuickUseSlot = QuickUseSlot.Bandage
            };
            writer.Reset();
            ProtocolCodec.WriteInput(writer, in inputIn);
            var r2 = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadInput(ref r2, out C2S_Input inputOut));
            Assert.Equal(inputIn.InputSeq, inputOut.InputSeq);
            Assert.Equal(inputIn.ClientTick, inputOut.ClientTick);
            Assert.Equal(inputIn.MoveX, inputOut.MoveX);
            Assert.Equal(inputIn.MoveY, inputOut.MoveY);
            Assert.Equal(inputIn.AimX, inputOut.AimX);
            Assert.Equal(inputIn.AimY, inputOut.AimY);
            Assert.Equal(inputIn.ActionFlags, inputOut.ActionFlags);
            Assert.Equal(inputIn.WeaponSlot, inputOut.WeaponSlot);
            Assert.Equal(inputIn.QuickUseSlot, inputOut.QuickUseSlot);
            Assert.Equal(0, r2.Remaining);

            var pingIn = new C2S_Ping { ClientTimestampMs = 1735689600123L };
            writer.Reset();
            ProtocolCodec.WritePing(writer, in pingIn);
            var r3 = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadPing(ref r3, out C2S_Ping pingOut));
            Assert.Equal(pingIn.ClientTimestampMs, pingOut.ClientTimestampMs);
            Assert.Equal(0, r3.Remaining);

            var discIn = new C2S_Disconnect { Reason = (byte)DisconnectReason.ClientQuit };
            writer.Reset();
            ProtocolCodec.WriteDisconnect(writer, in discIn);
            var r4 = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadDisconnect(ref r4, out C2S_Disconnect discOut));
            Assert.Equal(discIn.Reason, discOut.Reason);
            Assert.Equal(0, r4.Remaining);

            var welcomeIn = new S2C_Welcome
            {
                ProtocolVersion = ProtocolConstants.ProtocolVersion,
                PlayerNetId = 77u,
                WorldSeed = 2026,
                ChunksX = 16,
                ChunksY = 16,
                ChunkSize = 16,
                TickRateHz = 20,
                ServerTick = 9001u,
                SpawnX = -88.5f,
                SpawnY = 34.5f
            };
            writer.Reset();
            ProtocolCodec.WriteWelcome(writer, in welcomeIn);
            var r5 = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadWelcome(ref r5, out S2C_Welcome welcomeOut));
            Assert.Equal(welcomeIn.ProtocolVersion, welcomeOut.ProtocolVersion);
            Assert.Equal(welcomeIn.PlayerNetId, welcomeOut.PlayerNetId);
            Assert.Equal(welcomeIn.WorldSeed, welcomeOut.WorldSeed);
            Assert.Equal(welcomeIn.ChunksX, welcomeOut.ChunksX);
            Assert.Equal(welcomeIn.ChunksY, welcomeOut.ChunksY);
            Assert.Equal(welcomeIn.ChunkSize, welcomeOut.ChunkSize);
            Assert.Equal(welcomeIn.TickRateHz, welcomeOut.TickRateHz);
            Assert.Equal(welcomeIn.ServerTick, welcomeOut.ServerTick);
            Assert.Equal(welcomeIn.SpawnX, welcomeOut.SpawnX);
            Assert.Equal(welcomeIn.SpawnY, welcomeOut.SpawnY);
            Assert.Equal(0, r5.Remaining);

            var snapIn = new S2C_WorldSnapshot
            {
                ServerTick = 500u,
                LastProcessedInputSeq = 99u,
                OnlinePlayerCount = 64,
                WorldTimeOfDay = 0.625f,
                LocalVitals = new LocalPlayerVitalsDto
                {
                    Health = 87.5f,
                    MaxHealth = 100f,
                    Hunger = 74.2f,
                    Thirst = 68.1f,
                    Radiation = 12.5f,
                    Stamina = 64.5f,
                    StatusFlags = SurvivorStatusFlags.Bleeding | SurvivorStatusFlags.Sprinting,
                    Bandages = 3,
                    Medkits = 1,
                    Rations = 2,
                    WaterBottles = 4,
                    AntiRads = 2,
                    Resources = 3,
                    TargetResources = 5,
                    RunState = SurvivorRunState.Alive,
                    ActiveWeaponSlot = 3,
                    CurrentAmmo = 4,
                    ReserveAmmo = 15,
                    FireCooldown = 0.25f,
                    UnlockedWeaponsMask = 0b1111
                },
                Entered = new EntitySpawnRecord[]
                {
                    new EntitySpawnRecord
                    {
                        NetId = 10u,
                        Kind = (byte)EntityKind.Player,
                        SubType = 0,
                        X = 12.5f,
                        Y = -8.25f,
                        Vx = 2.1f,
                        Vy = -1.3f,
                        AimRad = 1.57f,
                        Hp = 90f,
                        MaxHp = 100f,
                        Flags = EntitySnapshotFlags.FlipX | EntitySnapshotFlags.IsMoving,
                        WeaponSlot = 3,
                        Label = "Alexandre"
                    }
                },
                Updated = new EntityStateRecord[]
                {
                    new EntityStateRecord
                    {
                        NetId = 22u,
                        X = -4.5f,
                        Y = 9.0f,
                        Vx = 0f,
                        Vy = 2.7f,
                        AimRad = 0.5f,
                        Hp = 50f,
                        Flags = EntitySnapshotFlags.HitFlash,
                        WeaponSlot = -1
                    }
                },
                ExitedNetIds = new uint[] { 101u, 102u, 103u }
            };
            writer.Reset();
            ProtocolCodec.WriteWorldSnapshot(writer, in snapIn);
            var r6 = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadWorldSnapshot(ref r6, out S2C_WorldSnapshot snapOut));
            Assert.Equal(snapIn.ServerTick, snapOut.ServerTick);
            Assert.Equal(snapIn.LastProcessedInputSeq, snapOut.LastProcessedInputSeq);
            Assert.Equal(snapIn.OnlinePlayerCount, snapOut.OnlinePlayerCount);
            Assert.Equal(snapIn.WorldTimeOfDay, snapOut.WorldTimeOfDay);
            Assert.Equal(snapIn.LocalVitals.Health, snapOut.LocalVitals.Health);
            Assert.Equal(snapIn.LocalVitals.Stamina, snapOut.LocalVitals.Stamina);
            Assert.Equal(snapIn.LocalVitals.StatusFlags, snapOut.LocalVitals.StatusFlags);
            Assert.Equal(snapIn.LocalVitals.Bandages, snapOut.LocalVitals.Bandages);
            Assert.Equal(snapIn.LocalVitals.Medkits, snapOut.LocalVitals.Medkits);
            Assert.Equal(snapIn.LocalVitals.Rations, snapOut.LocalVitals.Rations);
            Assert.Equal(snapIn.LocalVitals.WaterBottles, snapOut.LocalVitals.WaterBottles);
            Assert.Equal(snapIn.LocalVitals.AntiRads, snapOut.LocalVitals.AntiRads);
            Assert.Equal(snapIn.LocalVitals.UnlockedWeaponsMask, snapOut.LocalVitals.UnlockedWeaponsMask);
            Assert.Single(snapOut.Entered);
            Assert.Equal("Alexandre", snapOut.Entered[0].Label);
            Assert.Equal(10u, snapOut.Entered[0].NetId);
            Assert.Single(snapOut.Updated);
            Assert.Equal(22u, snapOut.Updated[0].NetId);
            Assert.Equal(new uint[] { 101u, 102u, 103u }, snapOut.ExitedNetIds);
            Assert.Equal(0, r6.Remaining);

            var eventsIn = new S2C_CombatEvents
            {
                ServerTick = 501u,
                Events = new CombatEvent[]
                {
                    new CombatEvent
                    {
                        Type = CombatEventType.MeleeSwing,
                        SourceNetId = 10u,
                        TargetNetId = 0u,
                        Position = new Vec2(3.5f, -4.5f),
                        Direction = new Vec2(1f, 0f),
                        SubType = 0,
                        Value = 32
                    },
                    new CombatEvent
                    {
                        Type = CombatEventType.ItemUsed,
                        SourceNetId = 10u,
                        TargetNetId = 10u,
                        Position = new Vec2(3.5f, -4.5f),
                        Direction = Vec2.Zero,
                        SubType = QuickUseSlot.Bandage,
                        Value = 1
                    }
                }
            };
            writer.Reset();
            ProtocolCodec.WriteCombatEvents(writer, in eventsIn);
            var r7 = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadCombatEvents(ref r7, out S2C_CombatEvents eventsOut));
            Assert.Equal(501u, eventsOut.ServerTick);
            Assert.Equal(2, eventsOut.Events.Length);
            Assert.Equal(CombatEventType.MeleeSwing, eventsOut.Events[0].Type);
            Assert.Equal(32, eventsOut.Events[0].Value);
            Assert.Equal(CombatEventType.ItemUsed, eventsOut.Events[1].Type);
            Assert.Equal(QuickUseSlot.Bandage, eventsOut.Events[1].SubType);
            Assert.Equal(0, r7.Remaining);

            var pongIn = new S2C_Pong
            {
                ClientTimestampMs = 1000L,
                ServerTimestampMs = 1050L,
                ServerTick = 502u
            };
            writer.Reset();
            ProtocolCodec.WritePong(writer, in pongIn);
            var r8 = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadPong(ref r8, out S2C_Pong pongOut));
            Assert.Equal(pongIn.ClientTimestampMs, pongOut.ClientTimestampMs);
            Assert.Equal(pongIn.ServerTimestampMs, pongOut.ServerTimestampMs);
            Assert.Equal(pongIn.ServerTick, pongOut.ServerTick);
            Assert.Equal(0, r8.Remaining);

            var noticeIn = new S2C_ServerNotice
            {
                Severity = (byte)NoticeSeverity.Warning,
                Message = "Radiation storm approaching!"
            };
            writer.Reset();
            ProtocolCodec.WriteServerNotice(writer, in noticeIn);
            var r9 = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadServerNotice(ref r9, out S2C_ServerNotice noticeOut));
            Assert.Equal(noticeIn.Severity, noticeOut.Severity);
            Assert.Equal(noticeIn.Message, noticeOut.Message);
            Assert.Equal(0, r9.Remaining);
        }

        [Fact]
        public void MalformedAndTruncatedPackets_FailSafelyWithoutThrowing()
        {
            Assert.False(ProtocolCodec.TryPeekPacketType(ReadOnlyMemory<byte>.Empty, out _));
            var emptyReader = new PacketReader(Array.Empty<byte>());
            Assert.False(ProtocolCodec.TryReadHello(ref emptyReader, out _));
            Assert.False(ProtocolCodec.TryReadInput(ref emptyReader, out _));
            Assert.False(ProtocolCodec.TryReadWorldSnapshot(ref emptyReader, out _));

            // Truncate a valid S2C_Welcome at every prefix length.
            var writer = new PacketWriter();
            ProtocolCodec.WriteWelcome(writer, new S2C_Welcome
            {
                ProtocolVersion = ProtocolConstants.ProtocolVersion,
                PlayerNetId = 1u,
                WorldSeed = 2026,
                ChunksX = 16,
                ChunksY = 16,
                ChunkSize = 16,
                TickRateHz = 20,
                ServerTick = 1u,
                SpawnX = 1f,
                SpawnY = 2f
            });
            byte[] validWelcome = writer.ToArray();
            for (int len = 0; len < validWelcome.Length; len++)
            {
                var truncated = new PacketReader(validWelcome, 0, len);
                Assert.False(ProtocolCodec.TryReadWelcome(ref truncated, out _));
            }

            // Truncate a valid C2S_Input at every prefix length.
            writer.Reset();
            ProtocolCodec.WriteInput(writer, new C2S_Input
            {
                InputSeq = 5u,
                ClientTick = 10u,
                MoveX = 1f,
                MoveY = 0f,
                AimX = 1f,
                AimY = 0f,
                ActionFlags = ActionFlags.Sprint,
                WeaponSlot = 0,
                QuickUseSlot = QuickUseSlot.Water
            });
            byte[] validInput = writer.ToArray();
            for (int len = 0; len < validInput.Length; len++)
            {
                var truncated = new PacketReader(validInput, 0, len);
                Assert.False(ProtocolCodec.TryReadInput(ref truncated, out _));
            }

            // NaN float in C2S_Input should be rejected.
            writer.Reset();
            ProtocolCodec.WriteInput(writer, new C2S_Input
            {
                InputSeq = 1u,
                ClientTick = 1u,
                MoveX = float.NaN,
                MoveY = 0f,
                AimX = 1f,
                AimY = 0f,
                ActionFlags = 0,
                WeaponSlot = -2,
                QuickUseSlot = 0
            });
            var nanReader = new PacketReader(writer.ToArray());
            Assert.False(ProtocolCodec.TryReadInput(ref nanReader, out _));

            // NameLen exceeding MaxPlayerNameBytes (24) should be rejected.
            byte[] badHello = new byte[40];
            badHello[0] = (byte)PacketType.C2S_Hello;
            badHello[1] = 2;
            badHello[2] = 0;
            badHello[3] = 30;
            var badHelloReader = new PacketReader(badHello);
            Assert.False(ProtocolCodec.TryReadHello(ref badHelloReader, out _));

            // Writer clamps names longer than 24 bytes.
            writer.Reset();
            ProtocolCodec.WriteHello(writer, new C2S_Hello
            {
                ProtocolVersion = ProtocolConstants.ProtocolVersion,
                PlayerName = "ThisPlayerNameIsWayTooLongFor24BytesLimit"
            });
            var clampedReader = new PacketReader(writer.ToArray());
            Assert.True(ProtocolCodec.TryReadHello(ref clampedReader, out C2S_Hello clampedHello));
            Assert.True(clampedHello.PlayerName.Length <= ProtocolConstants.MaxPlayerNameBytes);

            // EnteredCount exceeding MaxSnapshotEntities should be rejected.
            writer.Reset();
            writer.WriteByte((byte)PacketType.S2C_WorldSnapshot);
            writer.WriteUInt32(1u);
            writer.WriteUInt32(1u);
            writer.WriteUInt16(1);
            writer.WriteSingle(0.38f);
            for (int i = 0; i < 6; i++) writer.WriteSingle(100f);
            for (int i = 0; i < 6; i++) writer.WriteByte(1);
            writer.WriteInt32(0);
            writer.WriteInt32(5);
            writer.WriteByte(1);
            writer.WriteSByte(0);
            writer.WriteUInt16(12);
            writer.WriteUInt16(48);
            writer.WriteSingle(0f);
            writer.WriteUInt16(1);
            writer.WriteUInt16((ushort)(ProtocolConstants.MaxSnapshotEntities + 10));
            var badSnapReader = new PacketReader(writer.ToArray());
            Assert.False(ProtocolCodec.TryReadWorldSnapshot(ref badSnapReader, out _));

            // MsgLen exceeding MaxServerNoticeBytes should be rejected.
            writer.Reset();
            writer.WriteByte((byte)PacketType.S2C_ServerNotice);
            writer.WriteByte((byte)NoticeSeverity.Error);
            writer.WriteUInt16((ushort)(ProtocolConstants.MaxServerNoticeBytes + 5));
            var badNoticeReader = new PacketReader(writer.ToArray());
            Assert.False(ProtocolCodec.TryReadServerNotice(ref badNoticeReader, out _));

            // Mismatched opcode should be rejected.
            writer.Reset();
            ProtocolCodec.WritePing(writer, new C2S_Ping { ClientTimestampMs = 123L });
            var wrongOpReader = new PacketReader(writer.ToArray());
            Assert.False(ProtocolCodec.TryReadPong(ref wrongOpReader, out _));
        }
    }
}
