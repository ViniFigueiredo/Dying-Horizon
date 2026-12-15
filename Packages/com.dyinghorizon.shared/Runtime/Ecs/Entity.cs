using System;

namespace DyingHorizon.Shared.Ecs
{
    // Id == 0 is reserved for Entity.None.
    public readonly struct Entity : IEquatable<Entity>
    {
        public static readonly Entity None = new Entity(0, 0);

        public readonly int Id;
        public readonly int Generation;

        public Entity(int id, int generation)
        {
            Id = id;
            Generation = generation;
        }

        public bool IsValid => Id > 0;

        public bool Equals(Entity other) => Id == other.Id && Generation == other.Generation;

        public override bool Equals(object obj) => obj is Entity other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Id, Generation);

        public static bool operator ==(Entity left, Entity right) => left.Equals(right);

        public static bool operator !=(Entity left, Entity right) => !left.Equals(right);

        public override string ToString() => IsValid ? ("Entity(" + Id + ":v" + Generation + ")") : "Entity(None)";
    }
}
