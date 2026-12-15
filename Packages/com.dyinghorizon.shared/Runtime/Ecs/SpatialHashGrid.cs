using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.Ecs
{
    public sealed class SpatialHashGrid
    {
        private struct Entry
        {
            public int EntityId;
            public float X;
            public float Y;
        }

        private readonly float _cellSize;
        private readonly float _invCellSize;
        private readonly Dictionary<long, List<Entry>> _cells = new Dictionary<long, List<Entry>>(256);
        private readonly Dictionary<int, long> _entityToCell = new Dictionary<int, long>(256);
        private readonly Stack<List<Entry>> _listPool = new Stack<List<Entry>>(256);

        public SpatialHashGrid(float cellSize = 8.0f)
        {
            if (cellSize <= 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(cellSize), "Cell size must be positive.");
            }

            _cellSize = cellSize;
            _invCellSize = 1.0f / cellSize;
        }

        public float CellSize => _cellSize;

        public int Count => _entityToCell.Count;

        public void Clear()
        {
            foreach (KeyValuePair<long, List<Entry>> kv in _cells)
            {
                kv.Value.Clear();
                _listPool.Push(kv.Value);
            }

            _cells.Clear();
            _entityToCell.Clear();
        }

        public void Insert(int entityId, Vec2 position)
        {
            if (entityId <= 0)
            {
                return;
            }

            int cx = (int)MathF.Floor(position.X * _invCellSize);
            int cy = (int)MathF.Floor(position.Y * _invCellSize);
            long key = PackCellKey(cx, cy);

            if (_entityToCell.TryGetValue(entityId, out long prevKey))
            {
                if (prevKey == key)
                {
                    if (_cells.TryGetValue(key, out List<Entry> existingList))
                    {
                        for (int i = 0; i < existingList.Count; i++)
                        {
                            if (existingList[i].EntityId == entityId)
                            {
                                existingList[i] = new Entry
                                {
                                    EntityId = entityId,
                                    X = position.X,
                                    Y = position.Y
                                };
                                return;
                            }
                        }
                    }
                }
                else
                {
                    RemoveFromCell(prevKey, entityId);
                }
            }

            if (!_cells.TryGetValue(key, out List<Entry> cellList))
            {
                cellList = _listPool.Count > 0 ? _listPool.Pop() : new List<Entry>(16);
                _cells[key] = cellList;
            }

            cellList.Add(new Entry
            {
                EntityId = entityId,
                X = position.X,
                Y = position.Y
            });
            _entityToCell[entityId] = key;
        }

        public void Remove(int entityId)
        {
            if (!_entityToCell.TryGetValue(entityId, out long key))
            {
                return;
            }

            RemoveFromCell(key, entityId);
            _entityToCell.Remove(entityId);
        }

        public void QueryRadius(Vec2 center, float radius, List<int> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            results.Clear();
            if (radius < 0f)
            {
                return;
            }

            float radiusSq = radius * radius;
            int minCx = (int)MathF.Floor((center.X - radius) * _invCellSize);
            int maxCx = (int)MathF.Floor((center.X + radius) * _invCellSize);
            int minCy = (int)MathF.Floor((center.Y - radius) * _invCellSize);
            int maxCy = (int)MathF.Floor((center.Y + radius) * _invCellSize);

            for (int cx = minCx; cx <= maxCx; cx++)
            {
                for (int cy = minCy; cy <= maxCy; cy++)
                {
                    if (!_cells.TryGetValue(PackCellKey(cx, cy), out List<Entry> cellList))
                    {
                        continue;
                    }

                    for (int i = 0; i < cellList.Count; i++)
                    {
                        Entry e = cellList[i];
                        float dx = e.X - center.X;
                        float dy = e.Y - center.Y;
                        if (((dx * dx) + (dy * dy)) <= radiusSq)
                        {
                            results.Add(e.EntityId);
                        }
                    }
                }
            }
        }

        public void QueryAabb(float minX, float minY, float maxX, float maxY, List<int> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            results.Clear();
            if (maxX < minX || maxY < minY)
            {
                return;
            }

            int minCx = (int)MathF.Floor(minX * _invCellSize);
            int maxCx = (int)MathF.Floor(maxX * _invCellSize);
            int minCy = (int)MathF.Floor(minY * _invCellSize);
            int maxCy = (int)MathF.Floor(maxY * _invCellSize);

            for (int cx = minCx; cx <= maxCx; cx++)
            {
                for (int cy = minCy; cy <= maxCy; cy++)
                {
                    if (!_cells.TryGetValue(PackCellKey(cx, cy), out List<Entry> cellList))
                    {
                        continue;
                    }

                    for (int i = 0; i < cellList.Count; i++)
                    {
                        Entry e = cellList[i];
                        if (e.X >= minX && e.X <= maxX && e.Y >= minY && e.Y <= maxY)
                        {
                            results.Add(e.EntityId);
                        }
                    }
                }
            }
        }

        private void RemoveFromCell(long key, int entityId)
        {
            if (!_cells.TryGetValue(key, out List<Entry> cellList))
            {
                return;
            }

            for (int i = 0; i < cellList.Count; i++)
            {
                if (cellList[i].EntityId == entityId)
                {
                    int last = cellList.Count - 1;
                    cellList[i] = cellList[last];
                    cellList.RemoveAt(last);
                    break;
                }
            }

            if (cellList.Count == 0)
            {
                _cells.Remove(key);
                _listPool.Push(cellList);
            }
        }

        private static long PackCellKey(int cx, int cy)
        {
            return ((long)cx << 32) | (uint)cy;
        }
    }
}
