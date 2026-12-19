namespace Kafe2.Application.RestaurantWeb;

public readonly record struct PlanFloorInput(Guid FloorId,int WidthMm,int HeightMm);
public readonly record struct PlanPlacementInput(Guid FloorId,Guid SeatId,int Xmm,int Ymm,int RotationDegrees);

/// <summary>Server-authoritative placement validation; sizes are derived from trusted inventory.</summary>
public static class RestaurantPlanGeometry
{
    private const double Epsilon=1e-7;
    public static (int WidthMm,int DepthMm) Footprint(int capacity) => capacity switch
    {
        <=2=>(960,760), <=4=>(1180,850), <=6=>(1280,1000), _=>(1500,1050)
    };

    public static bool IsValid(IReadOnlyList<PlanFloorInput> floors,IReadOnlyDictionary<Guid,int> inventory,
        IReadOnlyList<PlanPlacementInput> placements)
    {
        if(floors.Count is <1 or >12||placements.Count is <1 or >200) return false;
        var map=new Dictionary<Guid,(PlanFloorInput Floor,List<(double X,double Y)[]> Outlines)>();
        foreach(var f in floors)
            if(f.FloorId==Guid.Empty||f.WidthMm is <500 or >1_000_000||f.HeightMm is <500 or >1_000_000||
               !map.TryAdd(f.FloorId,(f,[]))) return false;
        var used=new HashSet<Guid>();
        foreach(var p in placements)
        {
            if(p.SeatId==Guid.Empty||!used.Add(p.SeatId)||!inventory.TryGetValue(p.SeatId,out var capacity)||capacity<1||
               !map.TryGetValue(p.FloorId,out var slot)||p.Xmm<0||p.Ymm<0||p.Xmm>=slot.Floor.WidthMm||p.Ymm>=slot.Floor.HeightMm||
               p.RotationDegrees is <0 or >359) return false;
            var (width,depth)=Footprint(capacity);
            var (sin,cos)=Math.SinCos(p.RotationDegrees*Math.PI/180);
            (double X,double Y) Vertex(double x,double y)=>(p.Xmm+x*cos-y*sin,p.Ymm+x*sin+y*cos);
            var outline=new[]{Vertex(-width/2d,-depth/2d),Vertex(width/2d,-depth/2d),
                Vertex(width/2d,depth/2d),Vertex(-width/2d,depth/2d)};
            if(outline.Any(v=>v.X < -Epsilon || v.Y < -Epsilon || v.X > slot.Floor.WidthMm+Epsilon || v.Y > slot.Floor.HeightMm+Epsilon)||
               slot.Outlines.Any(other=>Overlaps(outline,other)))return false;
            slot.Outlines.Add(outline);
        }
        return true;
    }

    private static bool Overlaps((double X,double Y)[] a,(double X,double Y)[] b)
    {
        foreach(var shape in new[]{a,b})for(var i=0;i<2;i++)
        {
            var dx=shape[i+1].X-shape[i].X;var dy=shape[i+1].Y-shape[i].Y;
            var size=Math.Sqrt(dx*dx+dy*dy);
            double Project((double X,double Y) v)=>(-dy*v.X+dx*v.Y)/size;
            var pa=a.Select(Project).ToArray();var pb=b.Select(Project).ToArray();
            if(pa.Max()<=pb.Min()+Epsilon||pb.Max()<=pa.Min()+Epsilon)return false;
        }
        return true;
    }
}
