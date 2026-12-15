namespace DyingHorizon.Shared.Ecs
{
    public interface IEcsSystem
    {
        void Update(EcsWorld world, float dt);
    }
}
