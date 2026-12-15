namespace DyingHorizon.Shared.Protocol
{
    public enum PacketType : byte
    {
        None = 0x00,

        // Client -> Server (C2S)
        C2S_Hello = 0x01,
        C2S_Input = 0x02,
        C2S_Ping = 0x03,
        C2S_Disconnect = 0x04,

        // Server -> Client (S2C)
        S2C_Welcome = 0x81,
        S2C_WorldSnapshot = 0x82,
        S2C_CombatEvents = 0x83,
        S2C_Pong = 0x84,
        S2C_ServerNotice = 0x85
    }

    public static class ProtocolConstants
    {
        public const ushort ProtocolVersion = 2;
        public const int MaxPlayerNameBytes = 24;
        public const int MaxEntityLabelBytes = 32;
        public const int MaxServerNoticeBytes = 1024;
        public const int MaxInboundPacketBytes = 4096;
        public const int MaxSnapshotEntities = 512;
        public const int MaxCombatEventsPerPacket = 255;
    }

    public enum DisconnectReason : byte
    {
        ClientQuit = 0,
        ServerFull = 1,
        ProtocolMismatch = 2,
        Timeout = 3,
        Kicked = 4,
        ServerShutdown = 5
    }

    public enum NoticeSeverity : byte
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }
}
