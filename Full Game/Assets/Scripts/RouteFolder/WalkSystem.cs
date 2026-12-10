using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

[BurstCompile]
public partial struct WalkSystem : ISystem
{
    const float ArriveRadius = 0.15f; // на каком расстоянии точка считается достигнутой
    const float Gap = 0.1f;           // небольшой зазор между кубами

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        float dt = SystemAPI.Time.DeltaTime;

        // запоминаем, где стоят все ходоки
        var query = SystemAPI.QueryBuilder().WithAll<Walker, LocalTransform>().Build();
        var entities = query.ToEntityArray(Allocator.Temp);
        var others = query.ToComponentDataArray<LocalTransform>(Allocator.Temp);

        foreach (var (transform, walker, points, self) in
                 SystemAPI.Query<RefRW<LocalTransform>, RefRW<Walker>, DynamicBuffer<Waypoint>>()
                          .WithEntityAccess())
        {
            if (points.Length == 0) continue;

            // 1. идём к текущей точке маршрута
            float3 pos = transform.ValueRO.Position;
            float3 target = points[walker.ValueRO.TargetIndex].Position;
            float3 toTarget = target - pos;
            float distance = math.length(toTarget);

            if (distance <= ArriveRadius)
            {
                walker.ValueRW.TargetIndex = (walker.ValueRO.TargetIndex + 1) % points.Length;
            }
            else
            {
                float step = math.min(walker.ValueRO.Speed * dt, distance);
                pos += toTarget / distance * step;
            }

            // 2. выталкиваем себя из более главных кубов
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    if (entities[i].Index >= self.Index) continue; // главнее тот, у кого номер меньше

                    float3 other = others[i].Position;
                    float minDist = 0.5f * (others[i].Scale + transform.ValueRO.Scale) + Gap;

                    float dx = pos.x - other.x;
                    float dz = pos.z - other.z;
                    float overlapX = minDist - math.abs(dx);
                    float overlapZ = minDist - math.abs(dz);

                    if (overlapX > 0f && overlapZ > 0f)
                    {
                        // отодвигаемся по той оси, где залезли меньше
                        if (overlapX < overlapZ)
                            pos.x += dx >= 0f ? overlapX : -overlapX;
                        else
                            pos.z += dz >= 0f ? overlapZ : -overlapZ;
                    }
                }
            }

            transform.ValueRW.Position = pos;
        }
    }
}