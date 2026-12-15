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
                    maxHp = 45f;
                    colliderRadius = 0.40f;
                    moveSpeed = 3.55f;
                    detectionRadius = 13.0f;
                    attackDamage = 10f;
                    radiationDamage = 0f;
                    break;

                case MutantKind.MilitaryZombie:
                    maxHp = 135f;
                    colliderRadius = 0.48f;
                    moveSpeed = 2.25f;
                    detectionRadius = 12.0f;
                    attackDamage = 18f;
                    radiationDamage = 0f;
                    break;

                case MutantKind.IrradiatedBrute:
                    maxHp = 240f;
                    colliderRadius = 0.56f;
                    moveSpeed = 2.05f;
                    detectionRadius = 13.0f;
                    attackDamage = 28f;
                    radiationDamage = 22f;
                    break;

                case MutantKind.Walker:
                default:
                    maxHp = 65f;
                    colliderRadius = 0.44f;
                    moveSpeed = 1.85f;
                    detectionRadius = 10.0f;
                    attackDamage = 12f;
                    radiationDamage = 0f;
                    break;
            }
        }

        public static float GetPatrolSpeed(MutantKind kind)
        {
            switch (kind)
            {
                case MutantKind.Runner: return 1.5f;
                case MutantKind.MilitaryZombie: return 1.2f;
                case MutantKind.IrradiatedBrute: return 1.1f;
                case MutantKind.Walker:
                default:
                    return 1.0f;
            }
        }

        public static float GetAttackCooldown(MutantKind kind)
        {
            switch (kind)
            {
                case MutantKind.Runner: return 1.45f;
                case MutantKind.MilitaryZombie: return 1.85f;
                case MutantKind.IrradiatedBrute: return 2.15f;
                case MutantKind.Walker:
                default:
                    return 1.65f;
            }
        }

        public static float GetBleedChance(MutantKind kind)
        {
            switch (kind)
            {
                case MutantKind.Runner: return 0.35f;
                case MutantKind.MilitaryZombie: return 0.25f;
                case MutantKind.IrradiatedBrute: return 0.40f;
                case MutantKind.Walker:
                default:
                    return 0.20f;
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
