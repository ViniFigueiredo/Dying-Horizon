namespace DyingHorizon.Shared.Ecs
{
    public interface IComponentStore
    {
        int Count { get; }
        bool HasEntityId(int entityId);
        bool RemoveByEntityId(int entityId);
        void Clear();
    }
}
