using System;

namespace DyingHorizon.Shared.Ecs
{
    public sealed class ComponentStore<T> : IComponentStore where T : struct
    {
        private T[] _dense;
        private int[] _denseToEntityId;
        private int[] _sparse;
        private int _count;

        public ComponentStore(int initialDenseCapacity = 64, int initialSparseCapacity = 128)
        {
            if (initialDenseCapacity < 4) initialDenseCapacity = 4;
            if (initialSparseCapacity < 8) initialSparseCapacity = 8;

            _dense = new T[initialDenseCapacity];
            _denseToEntityId = new int[initialDenseCapacity];
            _sparse = new int[initialSparseCapacity];
            Array.Fill(_sparse, -1);
            _count = 0;
        }

        public int Count => _count;

        public Span<T> DenseValues => _dense.AsSpan(0, _count);

        public ReadOnlySpan<int> DenseEntityIds => _denseToEntityId.AsSpan(0, _count);

        public void Set(Entity entity, in T value)
        {
            if (!entity.IsValid)
            {
                throw new ArgumentException("Cannot set component on invalid entity.", nameof(entity));
            }

            SetByEntityId(entity.Id, in value);
        }

        public void SetByEntityId(int entityId, in T value)
        {
            if (entityId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(entityId), "Entity Id must be positive.");
            }

            EnsureSparseCapacity(entityId);

            int denseIndex = _sparse[entityId];
            if (denseIndex >= 0)
            {
                _dense[denseIndex] = value;
                return;
            }

            EnsureDenseCapacity(_count + 1);
            int newIndex = _count++;
            _dense[newIndex] = value;
            _denseToEntityId[newIndex] = entityId;
            _sparse[entityId] = newIndex;
        }

        public bool Has(Entity entity)
        {
            return entity.IsValid && HasEntityId(entity.Id);
        }

        public bool HasEntityId(int entityId)
        {
            return entityId > 0 && entityId < _sparse.Length && _sparse[entityId] >= 0;
        }

        public ref T Get(Entity entity)
        {
            if (!entity.IsValid)
            {
                throw new ArgumentException("Invalid entity handle.", nameof(entity));
            }

            return ref GetByEntityId(entity.Id);
        }

        public ref T GetByEntityId(int entityId)
        {
            if (entityId <= 0 || entityId >= _sparse.Length)
            {
                throw new InvalidOperationException("Entity " + entityId + " does not have component " + typeof(T).Name + ".");
            }

            int denseIndex = _sparse[entityId];
            if (denseIndex < 0)
            {
                throw new InvalidOperationException("Entity " + entityId + " does not have component " + typeof(T).Name + ".");
            }

            return ref _dense[denseIndex];
        }

        public bool TryGet(Entity entity, out T value)
        {
            if (!entity.IsValid)
            {
                value = default;
                return false;
            }

            return TryGetByEntityId(entity.Id, out value);
        }

        public bool TryGetByEntityId(int entityId, out T value)
        {
            if (entityId <= 0 || entityId >= _sparse.Length)
            {
                value = default;
                return false;
            }

            int denseIndex = _sparse[entityId];
            if (denseIndex < 0)
            {
                value = default;
                return false;
            }

            value = _dense[denseIndex];
            return true;
        }

        public bool Remove(Entity entity)
        {
            return entity.IsValid && RemoveByEntityId(entity.Id);
        }

        public bool RemoveByEntityId(int entityId)
        {
            if (entityId <= 0 || entityId >= _sparse.Length)
            {
                return false;
            }

            int denseIndex = _sparse[entityId];
            if (denseIndex < 0)
            {
                return false;
            }

            int lastIndex = _count - 1;
            if (denseIndex != lastIndex)
            {
                int movedEntityId = _denseToEntityId[lastIndex];
                _dense[denseIndex] = _dense[lastIndex];
                _denseToEntityId[denseIndex] = movedEntityId;
                _sparse[movedEntityId] = denseIndex;
            }

            _dense[lastIndex] = default;
            _denseToEntityId[lastIndex] = 0;
            _sparse[entityId] = -1;
            _count--;
            return true;
        }

        public void Clear()
        {
            for (int i = 0; i < _count; i++)
            {
                int id = _denseToEntityId[i];
                if (id >= 0 && id < _sparse.Length)
                {
                    _sparse[id] = -1;
                }

                _dense[i] = default;
                _denseToEntityId[i] = 0;
            }

            _count = 0;
        }

        private void EnsureSparseCapacity(int entityId)
        {
            if (entityId < _sparse.Length)
            {
                return;
            }

            int newSize = _sparse.Length;
            while (newSize <= entityId)
            {
                newSize *= 2;
            }

            int oldSize = _sparse.Length;
            Array.Resize(ref _sparse, newSize);
            Array.Fill(_sparse, -1, oldSize, newSize - oldSize);
        }

        private void EnsureDenseCapacity(int required)
        {
            if (required <= _dense.Length)
            {
                return;
            }

            int newSize = _dense.Length * 2;
            while (newSize < required)
            {
                newSize *= 2;
            }

            Array.Resize(ref _dense, newSize);
            Array.Resize(ref _denseToEntityId, newSize);
        }
    }
}
