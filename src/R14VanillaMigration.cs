// Generated from R14Interior_1119_backup.json.gz and vanilla_1120_spec.json by build_r14_1120.py.
using UnityEngine;

namespace TTAirship;

internal static class R14VanillaMigration
{
    internal sealed record Entry(int Id, Vector3 OldPos, float OldYaw, Vector3 OldFootOffset,
        float YawDeltaDeg, float TopDeltaY, bool ClearNewContainer = false);
    internal sealed record ShelfTier(float OldMinY, float OldMaxY, float DeltaY);
    internal sealed record RestingSync(int Id, int SupportId, Vector3 OldPos, Vector3 NewPos);

    static readonly Dictionary<int, Entry> entries = new()
    {
        [5] = new(5, new(3.6f, 1.11642f, 2.46f), -266.000005f, new(0f, 0f, -0.000001f), 0f, 0f),
        [6] = new(6, new(3.61f, 1.143208f, 2.460001f), -260.999999f, new(0.000001f, 0f, 0f), 0f, 0f),
        [10] = new(10, new(3.97f, 2.5208f, 3.09f), -202.000003f, Vector3.zero, 0f, 0f),
        [12] = new(12, new(1.72f, 1.019f, 5.639999f), -188.000002f, new(0f, 0f, -0.000001f), 0f, 0f),
        [13] = new(13, new(2.139999f, 1.019f, 5.68f), -163.000001f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [14] = new(14, new(2.98f, 1.019f, 5.65f), -270.000009f, Vector3.zero, 0f, 0.0054f),
        [17] = new(17, new(3.980001f, 2.5208f, 2.799999f), -180f, new(0.000001f, 0f, -0.000001f), 0f, 0f),
        [18] = new(18, new(3.980001f, 2.5315f, 2.799999f), -180f, new(0.000001f, 0f, -0.000001f), 0f, 0f),
        [20] = new(20, new(-3.62f, 1.004199f, 4.71f), 68.000007f, new(0f, 0f, 0.000001f), 0f, 0f),
        [24] = new(24, new(-2.39f, 0f, 4.07f), -196f, new(0f, 0f, -0.000001f), 0f, 0f),
        [26] = new(26, new(-1.74f, 1.019f, 5.650001f), -185f, new(0f, 0f, 0.000001f), 0f, 0f),
        [27] = new(27, new(-1.4f, 1.019f, 5.69f), -218.000003f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [29] = new(29, new(-3.98f, 2.5208f, 3.91f), -175f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [31] = new(31, new(2.96f, 0.002f, -1f), -180f, new(0f, 0f, -0.000001f), 0f, 0f),
        [32] = new(32, new(3.02f, 0.012f, -0.98f), -270.000009f, Vector3.zero, 0f, 0f),
        [33] = new(33, new(3.04f, 0.002f, -0.029999f), -536.999995f, new(0f, 0f, 0.000001f), 0f, 0f),
        [34] = new(34, new(2.99f, 0.002f, -1.960001f), -362f, new(0f, 0f, 0.000001f), 0f, 0f),
        [37] = new(37, new(2.98f, 0.887568f, -1.310001f), -351.000001f, new(0f, 0f, 0.000001f), 0f, 0f),
        [41] = new(41, new(-1.44f, 0.001f, -0.05f), -270.000009f, Vector3.zero, 0f, 0f),
        [42] = new(42, new(0f, 0.004f, 0.46f), -202.999995f, Vector3.zero, 0f, 0f),
        [43] = new(43, new(-3.03f, 0.004f, -0.06f), 14.000005f, Vector3.zero, 0f, 0f),
        [44] = new(44, new(-1.48f, 0.008f, -0.1f), -285.000006f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [45] = new(45, new(-1.44f, 0.571288f, -0.37f), -164.999998f, Vector3.zero, 0f, 0f),
        [53] = new(53, new(1.549999f, 1.075574f, -3.06f), -169.999999f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [54] = new(54, new(1.639999f, 2.05f, -3.433828f), -360f, new(0.000001f, 0f, 0.000001f), 0f, 0f),
        [55] = new(55, new(-0.470001f, 2.26f, -3.156419f), -360f, new(0.000001f, 0f, 0f), 0f, 0.0835f),
        [56] = new(56, new(-0.080001f, 2.775254f, -3.185f), -180f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [57] = new(57, new(-0.128001f, 2.775254f, -3.185f), -180f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [58] = new(58, new(-0.176001f, 2.775254f, -3.185f), -180f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [59] = new(59, new(-0.224001f, 2.775254f, -3.185f), -180f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [60] = new(60, new(-0.272001f, 2.775254f, -3.185f), -180f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [61] = new(61, new(-0.819999f, 2.774254f, -3.18f), -356.999995f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [63] = new(63, new(-3.6f, 0.596354f, 1.05f), -258.000009f, Vector3.zero, 0f, 0.0066f),
        [64] = new(64, new(-3.59f, 0.634353f, 1.025f), -264.99999f, Vector3.zero, 0f, 0f),
        [68] = new(68, new(0.004999f, 1.328709f, -8.08f), -180f, new(-0.000002f, 0f, 0f), 0f, 0f),
        [70] = new(70, new(2.91f, 1.73384f, -3.99f), -175f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [72] = new(72, new(-0.42f, 0.562f, -6.25f), -270.000009f, Vector3.zero, 0f, 0f),
        [73] = new(73, new(1.849998f, 2.15f, -8.515726f), -360f, new(0.000002f, 0f, 0f), 0f, 0f),
        [74] = new(74, new(0.385f, 1.330177f, -7.98f), -192.000004f, new(0f, 0f, -0.000001f), 0f, 0f),
        [76] = new(76, new(3.449998f, 1.32871f, -7.970001f), -167.999999f, new(-0.000002f, 0f, -0.000001f), 0f, 0f),
        [77] = new(77, new(1.640001f, 1.733841f, -4.044999f), -164.000002f, new(0.000001f, 0f, 0.000001f), 0f, 0f),
        [78] = new(78, new(2.2f, 1.733841f, -3.93f), -170.999999f, Vector3.zero, 0f, 0f),
        [80] = new(80, new(0.700001f, 0.562f, -3.93f), -95.00001f, new(0f, 0f, 0.000001f), 0f, 0.0359f, true),
        [81] = new(81, new(2.45f, 2.01f, -3.592121f), -180.000009f, new(0f, 0f, -0.000001f), 0f, 0f),
        [82] = new(82, new(0.319999f, 2.3f, -8.528865f), -180f, new(-0.000002f, 0f, 0f), 0f, 0f),
        [83] = new(83, new(3.819999f, 0.562f, -5.370001f), -178f, new(-0.000001f, 0f, -0.000001f), 0f, 0.0627f),
        [85] = new(85, new(-1.733759f, 2.121915f, -7.68f), -269.999991f, Vector3.zero, -90f, 0.0437f),
        [93] = new(93, new(0.02f, 2.181714f, -9.239999f), -188.000002f, new(0f, 0f, 0.000001f), 0f, 0f),
        [103] = new(103, new(0.560001f, 2.6f, -8.816608f), -89.999991f, new(0.000001f, 0f, 0.000001f), 0f, 0f),
        [104] = new(104, new(0.559998f, 3.5f, -8.883863f), -180f, new(-0.000001f, 0f, 0f), 0f, 0f),
        [115] = new(115, new(0.66f, 1.242f, -12.25f), -270.000009f, Vector3.zero, 0f, 0.0011f),
        [120] = new(120, new(-0.43f, 3.094117f, -12.525501f), -184f, new(0f, 0f, -0.000001f), 0f, 0.002f),
        [121] = new(121, new(-0.43f, 3.101325f, -12.5255f), -190.000001f, new(0f, 0f, 0.000001f), 0f, 0f),
        [125] = new(125, new(-0.890002f, 1.242f, -12.09f), -180f, new(-0.000003f, 0f, 0f), 0f, 0.0469f),
        [129] = new(129, new(-4.134511f, 1.025f, -5.86f), -269.999991f, Vector3.zero, -90f, 0.0011f),
        [141] = new(141, new(-4.024999f, 0.90694f, 8.85f), -109.000006f, new(0.000001f, 0f, 0.000001f), 0f, 0f),
        [152] = new(152, new(-4f, 2.5208f, 9.720001f), -185f, new(0f, 0f, 0.000001f), 0f, 0f),
        [155] = new(155, new(3.52f, 1.108316f, 18.879999f), -151.999998f, new(0.000002f, 0f, 0f), 0f, 0f),
        [157] = new(157, new(3.520003f, 0.615774f, 18.950001f), -180f, new(0.000004f, 0f, 0f), 0f, 0f),
        [158] = new(158, new(3.520004f, 0.615774f, 18.908001f), -180f, new(0.000004f, 0f, 0.000001f), 0f, 0f),
        [159] = new(159, new(3.520003f, 0.615774f, 18.866001f), -180f, new(0.000003f, 0f, 0.000001f), 0f, 0f),
        [160] = new(160, new(3.520003f, 0.615774f, 18.823999f), -180f, new(0.000004f, 0f, 0f), 0f, 0f),
        [161] = new(161, new(3.520004f, 0.615774f, 18.782f), -180f, new(0.000004f, 0f, 0.000001f), 0f, 0f),
        [162] = new(162, new(3.520003f, 0.615774f, 18.74f), -180f, new(0.000004f, 0f, 0.000001f), 0f, 0f),
        [163] = new(163, new(3.520003f, 0.615774f, 18.698f), -180f, new(0.000004f, 0f, 0f), 0f, 0f),
        [164] = new(164, new(3.520004f, 0.615774f, 18.656f), -180f, new(0.000004f, 0f, 0.000001f), 0f, 0f),
        [165] = new(165, new(3.52f, 0.615774f, 17.920002f), -263.000001f, new(0.000001f, 0f, 0f), 0f, 0f),
        [166] = new(166, new(3.52f, 0.653938f, 17.92f), -267.000006f, Vector3.zero, 0f, 0f),
        [167] = new(167, new(3.52f, 0.692102f, 17.92f), -271.000004f, new(0.000001f, 0f, 0f), 0f, 0f),
        [169] = new(169, new(-3.720001f, 0.001f, 16.299999f), -84.999992f, new(-0.000001f, 0f, -0.000002f), 0f, 0.2113f),
        [175] = new(175, new(4.250639f, 1.604807f, 16.034939f), -90.19086f, new(0.000001f, 0f, 0f), 0f, 0f),
    };

    static readonly Dictionary<int, ShelfTier[]> shelfTiers = new()
    {
        [169] = new ShelfTier[] { new(float.NegativeInfinity, 0.5747f, 0.0427f), new(0.5747f, 1.1367f, 0.1267f), new(1.1367f, float.PositiveInfinity, 0.2111f) },
    };

    static readonly Dictionary<int, RestingSync> restingSyncs = new()
    {
        [84] = new(84, 83, new(3.820002f, 1.018747f, -5.369999f), new(3.82f, 1.0814f, -5.37f)),
        [126] = new(126, 125, new(-0.890002f, 1.714818f, -12.09f), new(-0.89f, 1.7617f, -12.09f)),
        [130] = new(130, 129, new(-4.134538f, 1.279143f, -5.861536f), new(-4.168f, 1.2797f, -5.8615f)),
        [170] = new(170, 169, new(-3.717712f, 0.8577f, 16.351133f), new(-3.7177f, 0.9844f, 16.3511f)),
        [171] = new(171, 169, new(-3.72f, 0.2917f, 16.74f), new(-3.72f, 0.3344f, 16.74f)),
        [172] = new(172, 169, new(-3.693634f, 1.4157f, 15.700318f), new(-3.6936f, 1.6268f, 15.7003f)),
    };

    internal static bool TryGet(int id, out Entry entry) => entries.TryGetValue(id, out entry!);

    internal static bool TryResolveSurfaceDeltaY(int supportId, float itemOldY, out float deltaY)
    {
        if (shelfTiers.TryGetValue(supportId, out var tiers))
        {
            for (int i = 0; i < tiers.Length; i++)
            {
                var tier = tiers[i];
                if (itemOldY >= tier.OldMinY && itemOldY < tier.OldMaxY)
                {
                    deltaY = tier.DeltaY;
                    return MathF.Abs(deltaY) > 1e-5f;
                }
            }
            deltaY = 0f;
            return false;
        }
        if (entries.TryGetValue(supportId, out var entry) && MathF.Abs(entry.TopDeltaY) > 1e-5f)
        {
            deltaY = entry.TopDeltaY;
            return true;
        }
        deltaY = 0f;
        return false;
    }

    internal static bool TryGetRestingSync(int id, out RestingSync sync) => restingSyncs.TryGetValue(id, out sync!);
}
