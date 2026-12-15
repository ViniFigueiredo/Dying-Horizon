using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.Ecs
{
    public sealed class EcsWorld
    {
        private int[] _generations;
        private bool[] _alive;
        private int _nextEntityId;
        private readonly Stack<int> _freeIds = new Stack<int>(128);
        private readonly Queue<Entity> _destroyQueue = new Queue<Entity>(64);
        private readonly Dictionary<Type, IComponentStore> _storesByType = new Dictionary<Type, IComponentStore>(32);
        private readonly List<IComponentStore> _allStores = new List<IComponentStore>(32);
        private readonly Dictionary<uint, Entity> _netIdToEntity = new Dictionary<uint, Entity>(256);

        private uint _nextNetId = 1u;

        public const float DefaultDayCycleDurationSeconds = 360.0f;
        public const float InitialWorldTimeOfDay = 0.38f;

        public uint CurrentTick { get; set; }
        public float SimulationTime { get; set; }
        public float WorldTimeOfDay { get; set; } = InitialWorldTimeOfDay;
        public float FixedDeltaTime { get; }
        public bool IsServer { get; }
        public SpatialHashGrid SpatialGrid { get; }
        public List<CombatEvent> FrameEvents { get; } = new List<CombatEvent>(64);
        public DeterministicRng Rng { get; }
        public Dictionary<uint, string> EntityLabels { get; } = new Dictionary<uint, string>(64);
        public int AliveEntityCount { get; private set; }

        public EcsWorld(bool isServer = true, float fixedDeltaTime = 0.05f, float spatialCellSize = 8.0f, int rngSeed = 2026)
        {
            IsServer = isServer;
            FixedDeltaTime = fixedDeltaTime;
            SpatialGrid = new SpatialHashGrid(spatialCellSize);
            Rng = new DeterministicRng(rngSeed);

            _generations = new int[256];
            _alive = new bool[256];
            _nextEntityId = 1;
        }

        public Entity CreateEntity()
        {
            int id;
            if (_freeIds.Count > 0)
            {
                id = _freeIds.Pop();
            }
            else
            {
                id = _nextEntityId++;
                EnsureEntityCapacity(id);
                _generations[id] = 1;
            }

            _alive[id] = true;
            AliveEntityCount++;
            return new Entity(id, _generations[id]);
        }

        public bool IsAlive(Entity entity)
        {
            return entity.Id > 0
                && entity.Id < _nextEntityId
                && _alive[entity.Id]
                && _generations[entity.Id] == entity.Generation;
        }

        public bool IsAliveId(int entityId)
        {
            return entityId > 0 && entityId < _nextEntityId && _alive[entityId];
        }

        public Entity GetEntityById(int entityId)
        {
            if (!IsAliveId(entityId))
            {
                return Entity.None;
            }

            return new Entity(entityId, _generations[entityId]);
        }

        public void DestroyDeferred(Entity entity)
        {
            if (IsAlive(entity))
            {
                _destroyQueue.Enqueue(entity);
            }
        }

        public void FlushDestroyed()
        {
            ComponentStore<NetworkIdentity> netStore = null;
            if (_storesByType.TryGetValue(typeof(NetworkIdentity), out IComponentStore rawNetStore))
            {
                netStore = (ComponentStore<NetworkIdentity>)rawNetStore;
            }

            while (_destroyQueue.Count > 0)
            {
                Entity entity = _destroyQueue.Dequeue();
                if (!IsAlive(entity))
                {
                    continue;
                }

                if (netStore != null && netStore.TryGet(entity, out NetworkIdentity netId))
                {
                    if (_netIdToEntity.TryGetValue(netId.NetId, out Entity mapped) && mapped == entity)
                    {
                        _netIdToEntity.Remove(netId.NetId);
                    }

                    EntityLabels.Remove(netId.NetId);
                }

                SpatialGrid.Remove(entity.Id);

                for (int i = 0; i < _allStores.Count; i++)
                {
                    _allStores[i].RemoveByEntityId(entity.Id);
                }

                _alive[entity.Id] = false;
                _generations[entity.Id]++;
                if (_generations[entity.Id] <= 0)
                {
                    _generations[entity.Id] = 1;
                }

                AliveEntityCount--;
                _freeIds.Push(entity.Id);
            }
        }

        public uint AllocateNetworkId()
        {
            uint id = _nextNetId++;
            if (_nextNetId == 0u)
            {
                _nextNetId = 1u;
            }

            return id;
        }

        public void RegisterNetworkEntity(uint netId, Entity entity)
        {
            if (netId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(netId), "Network ID must be non-zero.");
            }

            if (!IsAlive(entity))
            {
                throw new InvalidOperationException("Cannot register a dead or invalid entity.");
            }

            _netIdToEntity[netId] = entity;
        }

        public void UnregisterNetworkEntity(uint netId)
        {
            _netIdToEntity.Remove(netId);
            EntityLabels.Remove(netId);
        }

        public bool TryGetByNetworkId(uint netId, out Entity entity)
        {
            if (_netIdToEntity.TryGetValue(netId, out Entity found) && IsAlive(found))
            {
                entity = found;
                return true;
            }

            entity = Entity.None;
            return false;
        }

        public ComponentStore<T> GetStore<T>() where T : struct
        {
            Type type = typeof(T);
            if (_storesByType.TryGetValue(type, out IComponentStore existing))
            {
                return (ComponentStore<T>)existing;
            }

            var created = new ComponentStore<T>();
            _storesByType[type] = created;
            _allStores.Add(created);
            return created;
        }

        public void Set<T>(Entity entity, in T component) where T : struct
        {
            if (!IsAlive(entity))
            {
                throw new InvalidOperationException("Cannot set component on dead or invalid entity " + entity + ".");
            }

            GetStore<T>().Set(entity, in component);
        }

        public ref T Get<T>(Entity entity) where T : struct
        {
            if (!IsAlive(entity))
            {
                throw new InvalidOperationException("Cannot get component from dead or invalid entity " + entity + ".");
            }

            return ref GetStore<T>().Get(entity);
        }

        public bool Has<T>(Entity entity) where T : struct
        {
            return IsAlive(entity) && GetStore<T>().Has(entity);
        }

        public bool TryGet<T>(Entity entity, out T component) where T : struct
        {
            if (!IsAlive(entity))
            {
                component = default;
                return false;
            }

            return GetStore<T>().TryGet(entity, out component);
        }

        public bool Remove<T>(Entity entity) where T : struct
        {
            if (!IsAlive(entity))
            {
                return false;
            }

            return GetStore<T>().Remove(entity);
        }

        public void ClearFrameEvents()
        {
            FrameEvents.Clear();
        }

        public void AdvanceTimeOfDay(float dt, float cycleDurationSeconds = DefaultDayCycleDurationSeconds)
        {
            if (dt <= 0f || cycleDurationSeconds <= 0f)
            {
                return;
            }

            float next = WorldTimeOfDay + (dt / cycleDurationSeconds);
            next -= MathF.Floor(next);
            WorldTimeOfDay = next;
        }

        private void EnsureEntityCapacity(int id)
        {
            if (id < _generations.Length)
            {
                return;
            }

            int newSize = _generations.Length * 2;
            while (newSize <= id)
            {
                newSize *= 2;
            }

            Array.Resize(ref _generations, newSize);
            Array.Resize(ref _alive, newSize);
        }
    }
}
