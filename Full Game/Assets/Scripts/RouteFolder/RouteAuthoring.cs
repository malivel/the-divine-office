using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

public class RouteAuthoring : MonoBehaviour
{
    public float Speed = 2f;
    public int Priority = 0; // меньше число — главнее
    public Transform[] Points;
    public Transform SpecialPoint; // точка, куда раз в минуту уходит случайный человечек

    class Baker : Baker<RouteAuthoring>
    {
        public override void Bake(RouteAuthoring authoring)
        {
            var entity = GetEntity(TransformUsageFlags.Dynamic);

            AddComponent(entity, new Walker
            {
                Speed = authoring.Speed,
                TargetIndex = 0,
                Priority = authoring.Priority,
                Lane = 0f,
                GoingToSpecial = false,
                SpecialPoint = authoring.SpecialPoint != null
                    ? (float3)authoring.SpecialPoint.position
                    : float3.zero
            });

            var buffer = AddBuffer<Waypoint>(entity);
            foreach (var point in authoring.Points)
            {
                if (point == null) continue;
                DependsOn(point);
                buffer.Add(new Waypoint { Position = point.position });
            }

            if (authoring.SpecialPoint != null)
                DependsOn(authoring.SpecialPoint);
        }
    }
}