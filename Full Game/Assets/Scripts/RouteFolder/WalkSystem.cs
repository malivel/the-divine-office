using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

public static class WalkConfig
{
    public const float ArriveRadius = 0.15f; // точка считается достигнутой
    public const float Gap = 0.05f;          // зазор между кубами
    public const float LookAhead = 1.5f;     // длина «коридора» вперёд
    public const float LaneOffset = 0.6f;    // на сколько уходим вправо при встрече
    public const float LaneSpeed = 2f;       // скорость ухода вбок, м/с
    public const float DetectRange = 4f;     // с какого расстояния замечаем встречного
}

// «снимок» куба на начало кадра
public struct WalkerSnapshot
{
    public float3 Position;
    public float3 Heading; // куда смотрит (к текущей цели)
    public float Size;
    public int Priority;   // меньше число — главнее
    public int Id;         // для равных приоритетов
}

// план шага куба на этот кадр
public struct WalkerPlan
{
    public float3 Desired;
    public bool Moving;
}

public static class WalkMath
{
    public static float Cheb(float3 a, float3 b)
    {
        return math.max(math.abs(a.x - b.x), math.abs(a.z - b.z));
    }

    // шаг запрещён, если он залезает в препятствие и сближает с ним
    public static bool Blocks(float3 from, float3 to, float3 obstacle, float minDist)
    {
        float now = Cheb(from, obstacle);
        float next = Cheb(to, obstacle);
        return next < minDist && next < now;
    }
}

// Фаза 1: снимок всех кубов
[BurstCompile]
partial struct SnapshotJob : IJobEntity
{
    [NativeDisableParallelForRestriction]
    public NativeArray<WalkerSnapshot> Snapshots;

    void Execute(Entity entity, [EntityIndexInQuery] int index,
                 in LocalTransform transform, in Walker walker,
                 DynamicBuffer<Waypoint> points)
    {
        float3 heading = float3.zero;
        int n = points.Length;

        if (walker.GoingToSpecial)
        {
            float3 to = walker.SpecialPoint - transform.Position;
            to.y = 0f;
            heading = math.normalizesafe(to);
        }
        else if (n > 0)
        {
            float3 to = points[walker.TargetIndex % n].Position - transform.Position;
            to.y = 0f;
            heading = math.normalizesafe(to);
        }

        Snapshots[index] = new WalkerSnapshot
        {
            Position = transform.Position,
            Heading = heading,
            Size = transform.Scale,
            Priority = walker.Priority,
            Id = entity.Index
        };
    }
}

// Фаза 2: планируем шаг и смещение вбок
[BurstCompile]
partial struct PlanJob : IJobEntity
{
    public float Dt;

    [ReadOnly] public NativeArray<WalkerSnapshot> Snapshots;

    [NativeDisableParallelForRestriction]
    public NativeArray<WalkerPlan> Plans;

    void Execute([EntityIndexInQuery] int index, in LocalTransform transform,
             ref Walker walker, DynamicBuffer<Waypoint> points)
{
    float3 pos = transform.Position;
    var plan = new WalkerPlan { Desired = pos, Moving = false };

    int n = points.Length;
    if (n == 0)
    {
        Plans[index] = plan;
        return;
    }

    if (walker.GoingToSpecial)
    {
        float3 to = walker.SpecialPoint - pos;
        to.y = 0f;
        float distToSpecial = math.length(to);

        if (distToSpecial <= WalkConfig.ArriveRadius)
        {
            Plans[index] = plan;
            return;
        }

        plan.Desired = pos + to / distToSpecial * math.min(walker.Speed * Dt, distToSpecial);
        plan.Moving = true;
        Plans[index] = plan;
        return;
    }

    var me = Snapshots[index];
    int target = walker.TargetIndex % n;
    float3 tgt = points[target].Position;
    float3 prev = points[(target + n - 1) % n].Position;

    float3 seg = tgt - prev;
    seg.y = 0f;
    float3 segDir = math.normalizesafe(seg);
    float3 right = new float3(segDir.z, 0f, -segDir.x);

    bool oncoming = false;
    for (int j = 0; j < Snapshots.Length; j++)
    {
        if (j == index) continue;

        var o = Snapshots[j];
        float3 d = o.Position - pos;
        d.y = 0f;

        float minDist = 0.5f * (o.Size + me.Size) + WalkConfig.Gap;
        float ahead = math.dot(d, segDir);
        float side = math.abs(math.dot(d, right));

        if (ahead > -minDist && ahead < WalkConfig.DetectRange &&
            side < minDist + WalkConfig.LaneOffset &&
            math.dot(o.Heading, segDir) < -0.5f)
        {
            oncoming = true;
            break;
        }
    }

    float targetLane = oncoming ? WalkConfig.LaneOffset * me.Size : 0f;
    float maxDelta = WalkConfig.LaneSpeed * Dt;
    walker.Lane += math.clamp(targetLane - walker.Lane, -maxDelta, maxDelta);

    float3 aim = tgt + right * walker.Lane;
    float3 to2 = aim - pos;
    to2.y = 0f;
    float dist = math.length(to2);

    if (dist <= WalkConfig.ArriveRadius)
    {
        walker.TargetIndex = (target + 1) % n;
    }
    else
    {
        float step = math.min(walker.Speed * Dt, dist);
        plan.Desired = pos + to2 / dist * step;
        plan.Moving = true;
    }

    Plans[index] = plan;
}
}

// Фаза 3: решаем, можно ли шагнуть, и двигаем куб
[BurstCompile]
[WithAll(typeof(Walker), typeof(Waypoint))]
partial struct MoveJob : IJobEntity
{
    [ReadOnly] public NativeArray<WalkerSnapshot> Snapshots;
    [ReadOnly] public NativeArray<WalkerPlan> Plans;

    void Execute([EntityIndexInQuery] int index, ref LocalTransform transform)
    {
        var plan = Plans[index];
        if (!plan.Moving) return;

        var me = Snapshots[index];
        float3 myDir = math.normalizesafe(plan.Desired - me.Position);

        for (int j = 0; j < Snapshots.Length; j++)
        {
            if (j == index) continue;

            var other = Snapshots[j];
            var otherPlan = Plans[j];

            float minDist = 0.5f * (me.Size + other.Size) + WalkConfig.Gap;
            bool otherIsHigher = other.Priority < me.Priority ||
                                 (other.Priority == me.Priority && other.Id < me.Id);

            // нельзя лезть в тело другого куба
            if (WalkMath.Blocks(me.Position, plan.Desired, other.Position, minDist)) return;

            if (!otherIsHigher) continue; // менее главных мы не ждём

            // нельзя лезть туда, куда шагнёт главный куб,
            // но только если мы сами не мешаем ему шагнуть
            bool otherBlockedByMe = otherPlan.Moving &&
                WalkMath.Blocks(other.Position, otherPlan.Desired, me.Position, minDist);

            if (otherPlan.Moving && !otherBlockedByMe &&
                WalkMath.Blocks(me.Position, plan.Desired, otherPlan.Desired, minDist)) return;

            // не въезжать в «коридор» главного куба
            float3 otherDir = otherPlan.Moving
                ? math.normalizesafe(otherPlan.Desired - other.Position)
                : float3.zero;

            bool inside = false; // я уже стою в его коридоре?
            bool hit = false;    // мой путь вперёд пересекает его коридор?
            for (int a = 0; a <= 2; a++)
            {
                float3 c = other.Position + otherDir * (WalkConfig.LookAhead * a * 0.5f);
                if (WalkMath.Cheb(me.Position, c) < minDist) inside = true;

                for (int b = 1; b <= 2; b++)
                {
                    float3 m = me.Position + myDir * (WalkConfig.LookAhead * b * 0.5f);
                    if (WalkMath.Cheb(m, c) < minDist) hit = true;
                }
            }
            if (hit && !inside) return; // ждём до въезда в коридор
        }

        transform.Position = plan.Desired;
    }
}

public partial struct WalkSystem : ISystem
{
    EntityQuery query;

    float timer;
    Unity.Mathematics.Random rng;

    public void OnCreate(ref SystemState state)
    {
        query = SystemAPI.QueryBuilder()
            .WithAll<Walker, Waypoint, LocalTransform>().Build();
        state.RequireForUpdate(query);

        timer = 15f;
        rng = new Unity.Mathematics.Random(12345);
    }

    public void OnUpdate(ref SystemState state)
    {
        int count = query.CalculateEntityCount();
        if (count == 0) return;

        timer -= SystemAPI.Time.DeltaTime;
        if (timer <= 0f)
        {
            timer = 60f;

            var arr = query.ToEntityArray(Allocator.Temp);
            if (arr.Length > 0)
            {
                var e = arr[rng.NextInt(0, arr.Length)];
                var w = SystemAPI.GetComponent<Walker>(e);
                if (!w.GoingToSpecial)
                {
                    w.GoingToSpecial = true;
                    SystemAPI.SetComponent(e, w);
                }
            }
            arr.Dispose();
        }


        var snapshots = new NativeArray<WalkerSnapshot>(count, Allocator.TempJob);
        var plans = new NativeArray<WalkerPlan>(count, Allocator.TempJob);

        state.Dependency = new SnapshotJob
        {
            Snapshots = snapshots
        }.ScheduleParallel(state.Dependency);

        state.Dependency = new PlanJob
        {
            Dt = SystemAPI.Time.DeltaTime,
            Snapshots = snapshots,
            Plans = plans
        }.ScheduleParallel(state.Dependency);

        state.Dependency = new MoveJob
        {
            Snapshots = snapshots,
            Plans = plans
        }.ScheduleParallel(state.Dependency);

        state.Dependency = snapshots.Dispose(state.Dependency);
        state.Dependency = plans.Dispose(state.Dependency);
    }
}