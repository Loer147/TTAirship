using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace TTAirship.R4;

/// <summary>Samples the R4 Blender bindings offline or in a Mod. Uses System.Numerics row vectors.</summary>
public sealed class AirshipRig
{
    public sealed record Input(string Property, double Min, double Max, double Default, string Kind);
    public sealed record Node(string Id, int Parent, string? Geometry);
    public sealed record Morph(int Node, string Name, string Mesh, string Input, Vector3[] Basis, int[] Indices, Vector3[] Deltas);
    public sealed record Light(int Node, string Material, string Input, Vector3 LinearColor, float MaxEmission);
    public sealed record Hit(int Node, string[] Inputs, string Source, Vector3[][] LocalBoxes);
    private sealed record Curve(string Input, int Node, int Field, int Axis, double[] X, float[] Y);
    private sealed class Pose
    {
        public Matrix4x4 Fixed;
        public bool Animated;
        public Vector3 Position, Euler, Scale;
    }

    public readonly IReadOnlyDictionary<string, Input> Inputs;
    public readonly Node[] Nodes;
    public readonly Morph[] Morphs;
    public readonly Light[] Lights;
    public readonly Hit[] Interactions;
    public readonly Matrix4x4[] LocalMatrices, WorldMatrices;
    public readonly float[] MorphWeight01, LampStrength;
    public readonly string SourceSha256;
    private readonly Dictionary<string, double> values;
    private readonly Curve[] curves;
    private readonly Pose[] poses;

    public AirshipRig(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (S(root,"format") != "ttairship-rig/1") throw new InvalidDataException("Unsupported binding format");
        SourceSha256 = S(root,"sha256");
        Inputs = root.GetProperty("inputs").EnumerateObject().ToDictionary(e => e.Name, e =>
            new Input(S(e.Value,"property"),D(e.Value,"min"),D(e.Value,"max"),D(e.Value,"default"),S(e.Value,"kind")));
        values = Inputs.ToDictionary(e => e.Key, e => e.Value.Default);
        var ns = root.GetProperty("nodes").EnumerateArray().ToArray();
        var index = ns.Select((n,i) => (S(n,"id"),i)).ToDictionary(x => x.Item1, x => x.i);
        Nodes = ns.Select(n => new Node(S(n,"id"), n.GetProperty("parent").GetString() is string p ? index[p] : -1,
            n.GetProperty("geometry").GetString())).ToArray();
        poses = ns.Select(n => n.TryGetProperty("local",out var loc)
            ? new Pose { Fixed = Matrix(loc) }
            : new Pose { Animated = true, Fixed = Matrix(n.GetProperty("inverseParent")), Position = V(n.GetProperty("position")),
                Euler = V(n.GetProperty("euler")), Scale = V(n.GetProperty("scale")) }).ToArray();
        curves = root.GetProperty("curves").EnumerateArray().Select(c => {
            var points = c.GetProperty("points").EnumerateArray().ToArray();
            int field = S(c,"field") switch { "location"=>0, "rotation_euler"=>1, "scale"=>2, _=>throw new InvalidDataException("Transform channel") };
            return new Curve(S(c,"input"), index[S(c,"node")], field, c.GetProperty("axis").GetInt32(),
                points.Select(p => p[0].GetDouble()).ToArray(), points.Select(p => p[1].GetSingle()).ToArray());
        }).ToArray();
        Morphs = root.GetProperty("morphs").EnumerateArray().Select(m => {
            var deltas = m.GetProperty("deltas").EnumerateArray().ToArray();
            return new Morph(index[S(m,"node")],S(m,"target"),S(m,"mesh"),S(m,"input"),
                m.GetProperty("basis").EnumerateArray().Select(p=>V(p)).ToArray(),
                deltas.Select(p=>p[0].GetInt32()).ToArray(),deltas.Select(p=>V(p,1)).ToArray());
        }).ToArray();
        Lights = root.GetProperty("lights").EnumerateArray().Select(l => new Light(index[S(l,"node")],
            S(l,"material"),S(l,"input"),V(l.GetProperty("linearColor")),(float)D(l,"maxEmission"))).ToArray();
        Interactions = root.GetProperty("interactions").EnumerateObject().Select(h => new Hit(index[h.Name],
            h.Value.GetProperty("inputs").EnumerateArray().Select(e=>e.GetString()!).ToArray(),S(h.Value,"source"),
            h.Value.GetProperty("boxes").EnumerateArray().Select(box=>box.EnumerateArray().Select(p=>V(p)).ToArray()).ToArray())).ToArray();
        LocalMatrices = new Matrix4x4[Nodes.Length]; WorldMatrices = new Matrix4x4[Nodes.Length];
        MorphWeight01 = new float[Morphs.Length]; LampStrength = new float[Lights.Length];
        Evaluate();
    }

    public void Set(string input, double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        var a = Inputs[input];
        if (a.Kind == "angle")
        {
            double period = a.Max - a.Min;
            value = a.Min + ((value - a.Min) % period + period) % period;
        }
        else
        {
            value = Math.Clamp(value,a.Min,a.Max);
            if (a.Kind == "detent") value = Math.Round(value,MidpointRounding.AwayFromZero);
        }
        values[input] = value;
    }

    public void Evaluate()
    {
        foreach (var curve in curves)
        {
            var p = poses[curve.Node];
            float v = Sample(curve,values[curve.Input]);
            switch (curve.Field)
            {
                case 0: Axis(ref p.Position,curve.Axis,v); break;
                case 1: Axis(ref p.Euler,curve.Axis,v); break;
                case 2: Axis(ref p.Scale,curve.Axis,v); break;
            }
        }
        for (int i=0; i<poses.Length; ++i)
        {
            var p = poses[i];
            var local = p.Fixed;
            if (p.Animated)
                local = Matrix4x4.CreateScale(p.Scale) * Matrix4x4.CreateRotationX(p.Euler.X)
                    * Matrix4x4.CreateRotationY(p.Euler.Y) * Matrix4x4.CreateRotationZ(p.Euler.Z)
                    * Matrix4x4.CreateTranslation(p.Position) * p.Fixed;
            LocalMatrices[i] = local;
            int parent = Nodes[i].Parent;
            WorldMatrices[i] = parent < 0 ? local : local * WorldMatrices[parent];
        }
        for (int i=0; i<Morphs.Length; ++i)
        {
            var m = Morphs[i]; var a = Inputs[m.Input];
            MorphWeight01[i] = (float)((values[m.Input]-a.Min)/(a.Max-a.Min));
        }
        for (int i=0; i<Lights.Length; ++i)
            LampStrength[i] = (float)values[Lights[i].Input] * Lights[i].MaxEmission;
    }

    // Coordinates for the project's game convention. unitToMetres must match the R4 mesh importer.
    // Change both vertices and transforms to the same basis, and apply the ship's scene pose once.
    public static Matrix4x4 ToGameMatrix(Matrix4x4 blender, float unitToMetres)
    {
        if (!(unitToMetres > 0) || !float.IsFinite(unitToMetres)) throw new ArgumentOutOfRangeException(nameof(unitToMetres));
        float u = unitToMetres;
        var change = new Matrix4x4(0,0,-u,0, u,0,0,0, 0,u,0,0, 0,0,0,1);
        Matrix4x4.Invert(change,out var inverse);
        return inverse * blender * change;
    }

    private static float Sample(Curve c,double x)
    {
        int k = Array.BinarySearch(c.X,x);
        if (k >= 0) return c.Y[k];
        k = ~k;
        if (k == 0) return c.Y[0];
        if (k == c.X.Length) return c.Y[k-1];
        double t = (x-c.X[k-1])/(c.X[k]-c.X[k-1]);
        return (float)(c.Y[k-1]+t*(c.Y[k]-c.Y[k-1]));
    }
    private static void Axis(ref Vector3 p,int axis,float v)
    {
        switch (axis) { case 0: p.X=v; break; case 1: p.Y=v; break; case 2: p.Z=v; break; default: throw new InvalidDataException("Axis"); }
    }
    private static string S(JsonElement e,string key) => e.GetProperty(key).GetString()!;
    private static double D(JsonElement e,string key) => e.GetProperty(key).GetDouble();
    private static Vector3 V(JsonElement e,int offset=0) => new(e[offset].GetSingle(),e[offset+1].GetSingle(),e[offset+2].GetSingle());
    private static Matrix4x4 Matrix(JsonElement e)
    {
        var v = e.EnumerateArray().Select(n=>n.GetSingle()).ToArray();
        return new Matrix4x4(v[0],v[4],v[8],v[12],v[1],v[5],v[9],v[13],v[2],v[6],v[10],v[14],v[3],v[7],v[11],v[15]);
    }
}
