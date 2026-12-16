using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.Components
{
    public enum MutantKind : byte
    {
        Walker = 0,
        Runner = 1,
        MilitaryZombie = 2,
        IrradiatedBrute = 3
    }

    public struct MutantAI
    {
        public MutantKind Kind;
        public Vec2 OriginPos;
        public Vec2 PatrolTarget;
        public Vec2 LastPos;
        public Vec2 AvoidTangent;
        public Vec2 InvestigatePos;
        public float MoveSpeed;
        public float PatrolSpeed;
        public float DetectionRadius;
        public float AttackDamage;
        public float RadiationDamage;
        public float BleedChance;
        public float AttackCooldown;
        public float PatrolWaitTimer;
        public float AvoidTimer;
        public float StuckTimer;
        public float InvestigateTimer;
        public float RespawnTimer;
        public bool HasInvestigateTarget;
        public bool IsDead;

        public static void GetStats(
            MutantKind kind,
            out float maxHp,
            out float colliderRadius,
            out float moveSpeed,
            out float detectionRadius,
            out float attackDamage,
            out float radiationDamage)
        {
            switch (kind)
            {
                case MutantKind.Runner:
                    maxHp = 35f;
                    colliderRadius = 0.40f;
                    moveSpeed = 1.85f;
                    detectionRadius = 10.0f;
                    attackDamage = 6f;
                    radiationDamage = 0f;
                    break;

                case MutantKind.MilitaryZombie:
                    maxHp = 95f;
                    colliderRadius = 0.48f;
                    moveSpeed = 1.30f;
                    detectionRadius = 9.5f;
                    attackDamage = 11f;
                    radiationDamage = 0f;
                    break;

                case MutantKind.IrradiatedBrute:
                    maxHp = 165f;
                    colliderRadius = 0.56f;
                    moveSpeed = 1.15f;
                    detectionRadius = 10.0f;
                    attackDamage = 16f;
                    radiationDamage = 12f;
                    break;

                case MutantKind.Walker:
                default:
                    maxHp = 50f;
                    colliderRadius = 0.44f;
                    moveSpeed = 1.10f;
                    detectionRadius = 8.5f;
                    attackDamage = 7f;
                    radiationDamage = 0f;
                    break;
            }
        }

        public static float GetPatrolSpeed(MutantKind kind)
        {
            switch (kind)
            {
                case MutantKind.Runner: return 0.90f;
                case MutantKind.MilitaryZombie: return 0.75f;
                case MutantKind.IrradiatedBrute: return 0.65f;
                case MutantKind.Walker:
                default:
                    return 0.65f;
            }
        }

        public static float GetAttackCooldown(MutantKind kind)
        {
            switch (kind)
            {
                case MutantKind.Runner: return 1.90f;
                case MutantKind.MilitaryZombie: return 2.25f;
                case MutantKind.IrradiatedBrute: return 2.50f;
                case MutantKind.Walker:
                default:
                    return 2.10f;
            }
        }

        public static float GetBleedChance(MutantKind kind)
        {
            switch (kind)
            {
                case MutantKind.Runner: return 0.15f;
                case MutantKind.MilitaryZombie: return 0.15f;
                case MutantKind.IrradiatedBrute: return 0.20f;
                case MutantKind.Walker:
                default:
                    return 0.10f;
            }
        }

        public static MutantAI Create(MutantKind kind, Vec2 originPos)
        {
            GetStats(kind, out _, out _, out float speed, out float detect, out float dmg, out float radDmg);
            return new MutantAI
            {
                Kind = kind,
                OriginPos = originPos,
                PatrolTarget = originPos,
                LastPos = originPos,
                AvoidTangent = Vec2.Zero,
                InvestigatePos = Vec2.Zero,
                MoveSpeed = speed,
                PatrolSpeed = GetPatrolSpeed(kind),
                DetectionRadius = detect,
                AttackDamage = dmg,
                RadiationDamage = radDmg,
                BleedChance = GetBleedChance(kind),
                AttackCooldown = 0f,
                PatrolWaitTimer = 0.5f,
                AvoidTimer = 0f,
                StuckTimer = 0f,
                InvestigateTimer = 0f,
                RespawnTimer = 0f,
                HasInvestigateTarget = false,
                IsDead = false
            };
        }
    }
}
