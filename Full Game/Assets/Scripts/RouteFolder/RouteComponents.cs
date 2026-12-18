using Unity.Entities;
using Unity.Mathematics;

// одна точка маршрута
[InternalBufferCapacity(8)]
public struct Waypoint : IBufferElementData
{
    public float3 Position;
}

// данные ходока
public struct Walker : IComponentData
{
    public float Speed;     // скорость, метров в секунду
    public int TargetIndex; // к какой точке по счёту идёт сейчас
    public int Priority;    // меньше число — главнее
    public float Lane;      // на сколько сейчас смещён вправо от линии
    public bool GoingToSpecial; // идёт/стоит в спец-точке
    public float3 SpecialPoint; // куда идти
}