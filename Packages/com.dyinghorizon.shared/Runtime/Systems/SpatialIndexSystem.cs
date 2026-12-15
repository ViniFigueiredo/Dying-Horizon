using System;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;

namespace DyingHorizon.Shared.Systems
{
    public sealed class SpatialIndexSystem : IEcsSystem
    {
        public void Update(EcsWorld world, float dt)
        {
            _ = dt;
            SpatialHashGrid grid = world.SpatialGrid;
            grid.Clear();

            ComponentStore<Transform2D> transforms = world.GetStore<Transform2D>();
            ComponentStore<NetworkIdentity> identities = world.GetStore<NetworkIdentity>();

            Span<Transform2D> denseTransforms = transforms.DenseValues;
            ReadOnlySpan<int> entityIds = transforms.DenseEntityIds;

            for (int i = 0; i < entityIds.Length; i++)
            {
                int entityId = entityIds[i];
                if (!identities.HasEntityId(entityId))
                {
                    continue;
                }

                grid.Insert(entityId, denseTransforms[i].Position);
            }
        }
    }
}
