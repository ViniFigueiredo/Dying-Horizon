namespace DyingHorizon.Shared.Components
{
    public enum LootKind : byte
    {
        ResourceCrate = 0,
        WeaponPickup = 1,
        Medkit = 2,
        Ration = 3,
        AntiRad = 4,
        Bandage = 5,
        WaterBottle = 6
    }

    public struct LootItem
    {
        public LootKind Kind;
        public byte SubType;
        public int Amount;
        public bool IsAvailable;
        public float RespawnTimer;
        public float RespawnDuration;

        public static LootItem Create(LootKind kind, byte subType = 0, int amount = 1)
        {
            float respawn = kind == LootKind.WeaponPickup ? 6.0f : 30.0f;
            return new LootItem
            {
                Kind = kind,
                SubType = subType,
                Amount = amount,
                IsAvailable = true,
                RespawnTimer = 0f,
                RespawnDuration = respawn
            };
        }
    }
}
