using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json.Serialization;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Trader;
using MelonLoader;
using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

internal sealed class R4TraderMountPose
{
    public float[] Position { get; set; } = Array.Empty<float>();
    public float Yaw { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public R4CargoKey? SupportKey { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int SupportTraderKind { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? SupportOffset { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float SupportYaw { get; set; }

    internal bool Valid => Position is { Length: 3 } && Position.All(float.IsFinite) && float.IsFinite(Yaw);

    internal R4TraderMountPose Copy() => new()
    {
        Position = Position is { Length: 3 } ? new[] { Position[0], Position[1], Position[2] } : Array.Empty<float>(),
        Yaw = Yaw,
        SupportKey = SupportKey?.Copy(),
        SupportTraderKind = SupportTraderKind,
        SupportOffset = SupportOffset is { Length: 3 } ? new[] { SupportOffset[0], SupportOffset[1], SupportOffset[2] } : null,
        SupportYaw = SupportYaw
    };
}

internal sealed class R4TraderMountState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public R4TraderMountPose? Radio { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public R4TraderMountPose? Box { get; set; }

    internal bool HasAny => (Radio != null && Radio.Valid) || (Box != null && Box.Valid);
}

internal static class R4TraderMoving
{
    internal const int KindNone = 0, KindRadio = 1, KindBox = 2;
    const BindingFlags AnyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    sealed class Binding
    {
        internal readonly Func<object?> GetPlacementFile;
        internal readonly Action LoadIfNewSession;
        internal readonly Func<object, object?> GetRadioRecord;
        internal readonly Func<object, object?> GetBoxRecord;

        internal readonly Func<object, bool> GetTaken;
        internal readonly Func<object, bool> GetCarrying;
        internal readonly Func<object, bool> GetPlaced;
        internal readonly Action<object, bool> SetPlaced;
        internal readonly Func<object, bool> GetAsReal;
        internal readonly Action<object, bool> SetAsReal;
        internal readonly Func<object, string?> GetScene;
        internal readonly Action<object, string> SetScene;
        internal readonly Func<object, string?> GetOriginObjScene;
        internal readonly Func<object, string?> GetOriginActiveScene;
        internal readonly Func<object, Vector3> GetPos;
        internal readonly Func<object, float> GetYaw;
        internal readonly Func<object, Quaternion> GetOriginRot;
        internal readonly Action<object, Vector3, float> SetWorldPoseValues;
        internal readonly Action<object, string, Vector3, float> SetPlaceValues;

        internal readonly Func<GameObject?> GetRadioObj;
        internal readonly Func<GameObject?> GetBoxObj;
        internal readonly Func<bool> GetRadioIsClone;
        internal readonly Action WorldApply;
        internal readonly Action HookUpTrade;
        internal readonly Func<object, GameObject?> FindVanillaRadio;

        internal readonly Func<int> GetCarryKind;
        internal readonly Func<GameObject?> GetPreviewObj;
        internal readonly Func<bool> GetPlacementBusy;
        internal readonly Func<bool>? GetPlacementPlaced;
        internal readonly Func<Vector3>? GetPlacementStartPos;
        internal readonly Func<Vector3>? GetPlacementPos;
        internal readonly Action<Vector3>? SetPlacementPos;
        internal readonly Func<float>? GetPlacementYaw;
        internal readonly Action<float>? SetPlacementYaw;

        internal readonly Func<object?> GetSettings;
        internal readonly Func<GameObject?> GetArmedObj;
        internal readonly Func<bool> GetRemoteTradeActive;
        internal readonly Func<string, bool> HasRadioTemplate;
        internal readonly Func<bool> IsHarvesting;
        internal readonly Func<bool> IsRadioCloneBusy;
        internal readonly Action? RadioCloneTick;

        internal readonly Func<object, bool> GetEnableRadio;
        internal readonly Func<object, bool> GetEnableBox;
        internal readonly Func<object, bool> GetDeliverToMovedBox;
        internal readonly Func<object, KeyCode> GetCarryKey;

        internal readonly Func<int> GetCrosshairTargetType;

        internal Binding(Assembly asm)
        {
            Type ReqType(string fullName) => asm.GetType(fullName, throwOnError: true)!;
            FieldInfo ReqField(Type t, string name) => t.GetField(name, AnyMember)
                ?? throw new MissingFieldException(t.FullName, name);
            MethodInfo ReqMethod(Type t, string name, Type[]? types = null)
                => (types == null ? t.GetMethod(name, AnyMember) : t.GetMethod(name, AnyMember, null, types, null))
                ?? throw new MissingMethodException(t.FullName, name);

            var tSaveData = ReqType("TraderMoving.SaveData");
            var tPlacementFile = ReqType("TraderMoving.PlacementFile");
            var tItemRecord = ReqType("TraderMoving.ItemRecord");
            var tWorld = ReqType("TraderMoving.World");
            var tCarryState = ReqType("TraderMoving.CarryState");
            var tPlacement = ReqType("TraderMoving.Placement");
            var tModMain = ReqType("TraderMoving.ModMain");
            var tSettings = ReqType("TraderMoving.Settings");
            var tCarryTarget = ReqType("TraderMoving.CarryTarget");
            var tRemoteTrade = ReqType("TraderMoving.RemoteTrade");
            var tRadioClone = ReqType("TraderMoving.RadioClone");

            GetPlacementFile = StaticRefGetter<object>(ReqField(tSaveData, "Current"));
            LoadIfNewSession = (Action)Delegate.CreateDelegate(typeof(Action), ReqMethod(tSaveData, "LoadIfNewSession", Type.EmptyTypes));
            GetRadioRecord = InstanceRefGetter<object>(tPlacementFile, ReqField(tPlacementFile, "radio"));
            GetBoxRecord = InstanceRefGetter<object>(tPlacementFile, ReqField(tPlacementFile, "box"));

            GetTaken = InstanceValGetter<bool>(tItemRecord, ReqField(tItemRecord, "taken"));
            GetCarrying = InstanceValGetter<bool>(tItemRecord, ReqField(tItemRecord, "carrying"));
            GetPlaced = InstanceValGetter<bool>(tItemRecord, ReqField(tItemRecord, "placed"));
            SetPlaced = InstanceSetter<bool>(tItemRecord, ReqField(tItemRecord, "placed"));
            GetAsReal = InstanceValGetter<bool>(tItemRecord, ReqField(tItemRecord, "asReal"));
            SetAsReal = InstanceSetter<bool>(tItemRecord, ReqField(tItemRecord, "asReal"));
            GetScene = InstanceRefGetter<string>(tItemRecord, ReqField(tItemRecord, "scene"));
            SetScene = InstanceSetter<string>(tItemRecord, ReqField(tItemRecord, "scene"));
            GetOriginObjScene = InstanceRefGetter<string>(tItemRecord, ReqField(tItemRecord, "originObjScene"));
            GetOriginActiveScene = InstanceRefGetter<string>(tItemRecord, ReqField(tItemRecord, "originActiveScene"));
            GetYaw = InstanceValGetter<float>(tItemRecord, ReqField(tItemRecord, "yaw"));

            var fPx = ReqField(tItemRecord, "px");
            var fPy = ReqField(tItemRecord, "py");
            var fPz = ReqField(tItemRecord, "pz");
            var fYaw = ReqField(tItemRecord, "yaw");
            var fScene = ReqField(tItemRecord, "scene");
            var fOrx = ReqField(tItemRecord, "orx");
            var fOry = ReqField(tItemRecord, "ory");
            var fOrz = ReqField(tItemRecord, "orz");
            var fOrw = ReqField(tItemRecord, "orw");

            {
                var pObj = Expression.Parameter(typeof(object), "rec");
                var cast = Expression.Convert(pObj, tItemRecord);
                var ctor = typeof(Vector3).GetConstructor(new[] { typeof(float), typeof(float), typeof(float) })!;
                var body = Expression.New(ctor, Expression.Field(cast, fPx), Expression.Field(cast, fPy), Expression.Field(cast, fPz));
                GetPos = Expression.Lambda<Func<object, Vector3>>(body, pObj).Compile();
            }
            {
                var pObj = Expression.Parameter(typeof(object), "rec");
                var cast = Expression.Convert(pObj, tItemRecord);
                var ctor = typeof(Quaternion).GetConstructor(new[] { typeof(float), typeof(float), typeof(float), typeof(float) })!;
                var body = Expression.New(ctor,
                    Expression.Field(cast, fOrx), Expression.Field(cast, fOry),
                    Expression.Field(cast, fOrz), Expression.Field(cast, fOrw));
                GetOriginRot = Expression.Lambda<Func<object, Quaternion>>(body, pObj).Compile();
            }
            {
                var pObj = Expression.Parameter(typeof(object), "rec");
                var pPos = Expression.Parameter(typeof(Vector3), "pos");
                var pYaw = Expression.Parameter(typeof(float), "yaw");
                var cast = Expression.Convert(pObj, tItemRecord);
                var body = Expression.Block(
                    Expression.Assign(Expression.Field(cast, fPx), Expression.PropertyOrField(pPos, nameof(Vector3.x))),
                    Expression.Assign(Expression.Field(cast, fPy), Expression.PropertyOrField(pPos, nameof(Vector3.y))),
                    Expression.Assign(Expression.Field(cast, fPz), Expression.PropertyOrField(pPos, nameof(Vector3.z))),
                    Expression.Assign(Expression.Field(cast, fYaw), pYaw));
                SetWorldPoseValues = Expression.Lambda<Action<object, Vector3, float>>(body, pObj, pPos, pYaw).Compile();
            }
            {
                var pObj = Expression.Parameter(typeof(object), "rec");
                var pScene = Expression.Parameter(typeof(string), "scene");
                var pPos = Expression.Parameter(typeof(Vector3), "pos");
                var pYaw = Expression.Parameter(typeof(float), "yaw");
                var cast = Expression.Convert(pObj, tItemRecord);
                var body = Expression.Block(
                    Expression.Assign(Expression.Field(cast, fScene), pScene),
                    Expression.Assign(Expression.Field(cast, fPx), Expression.PropertyOrField(pPos, nameof(Vector3.x))),
                    Expression.Assign(Expression.Field(cast, fPy), Expression.PropertyOrField(pPos, nameof(Vector3.y))),
                    Expression.Assign(Expression.Field(cast, fPz), Expression.PropertyOrField(pPos, nameof(Vector3.z))),
                    Expression.Assign(Expression.Field(cast, fYaw), pYaw));
                SetPlaceValues = Expression.Lambda<Action<object, string, Vector3, float>>(body, pObj, pScene, pPos, pYaw).Compile();
            }

            GetRadioObj = StaticRefGetter<GameObject>(ReqField(tWorld, "_radioObj"));
            GetBoxObj = StaticRefGetter<GameObject>(ReqField(tWorld, "_boxObj"));
            GetRadioIsClone = StaticValGetter<bool>(ReqField(tWorld, "_radioIsClone"));
            WorldApply = (Action)Delegate.CreateDelegate(typeof(Action), ReqMethod(tWorld, "Apply", Type.EmptyTypes));
            HookUpTrade = (Action)Delegate.CreateDelegate(typeof(Action), ReqMethod(tWorld, "HookUpTrade", Type.EmptyTypes));
            {
                var mFind = ReqMethod(tWorld, "FindVanillaRadio", new[] { tItemRecord });
                var pObj = Expression.Parameter(typeof(object), "rec");
                var body = Expression.Call(mFind, Expression.Convert(pObj, tItemRecord));
                FindVanillaRadio = Expression.Lambda<Func<object, GameObject?>>(body, pObj).Compile();
            }

            {
                var fKind = ReqField(tCarryState, "Kind");
                GetCarryKind = Expression.Lambda<Func<int>>(Expression.Convert(Expression.Field(null, fKind), typeof(int))).Compile();
            }
            GetPreviewObj = StaticRefGetter<GameObject>(ReqField(tPlacement, "_preview"));
            GetPlacementBusy = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), ReqMethod(tPlacement, "get_Busy", Type.EmptyTypes));
            if (tPlacement.GetField("_placed", AnyMember) is { FieldType: var ftPlaced } fPlaced && ftPlaced == typeof(bool))
                GetPlacementPlaced = StaticValGetter<bool>(fPlaced);
            if (tPlacement.GetField("_startPos", AnyMember) is { FieldType: var ftStartPos } fStartPos && ftStartPos == typeof(Vector3))
                GetPlacementStartPos = StaticValGetter<Vector3>(fStartPos);
            if (tPlacement.GetField("_pos", AnyMember) is { FieldType: var ftPos } fPos && ftPos == typeof(Vector3))
            {
                GetPlacementPos = StaticValGetter<Vector3>(fPos);
                SetPlacementPos = StaticSetter<Vector3>(fPos);
            }
            if (tPlacement.GetField("_yaw", AnyMember) is { FieldType: var ftYawPlace } fYawPlace && ftYawPlace == typeof(float))
            {
                GetPlacementYaw = StaticValGetter<float>(fYawPlace);
                SetPlacementYaw = StaticSetter<float>(fYawPlace);
            }

            GetSettings = StaticRefGetter<object>(ReqField(tModMain, "Settings"));
            GetArmedObj = StaticRefGetter<GameObject>(ReqField(tModMain, "_armed"));
            GetRemoteTradeActive = StaticValGetter<bool>(ReqField(tRemoteTrade, "Active"));
            HasRadioTemplate = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>), ReqMethod(tRadioClone, "HasTemplate", new[] { typeof(string) }));
            IsHarvesting = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), ReqMethod(tRadioClone, "get_Harvesting", Type.EmptyTypes));
            if (tRadioClone.GetMethod("get_Busy", AnyMember, null, Type.EmptyTypes, null) is { ReturnType: var rtBusy } mBusy && rtBusy == typeof(bool))
                IsRadioCloneBusy = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), mBusy);
            else
                IsRadioCloneBusy = IsHarvesting;
            if (tRadioClone.GetMethod("Tick", AnyMember, null, Type.EmptyTypes, null) is { ReturnType: var rtTick } mTick && rtTick == typeof(void))
                RadioCloneTick = (Action)Delegate.CreateDelegate(typeof(Action), mTick);

            GetEnableRadio = InstanceValGetter<bool>(tSettings, ReqField(tSettings, "EnableRadio"));
            GetEnableBox = InstanceValGetter<bool>(tSettings, ReqField(tSettings, "EnableExchangeBox"));
            GetDeliverToMovedBox = InstanceValGetter<bool>(tSettings, ReqField(tSettings, "DeliverToMovedBox"));
            GetCarryKey = InstanceValGetter<KeyCode>(tSettings, ReqField(tSettings, "CarryKey"));

            var underCrosshairMethod = tCarryTarget.GetMethods(AnyMember)
                .FirstOrDefault(m => m.Name == "UnderCrosshair" && m.GetParameters().Length == 2)
                ?? throw new MissingMethodException(tCarryTarget.FullName, "UnderCrosshair");
            {
                var ps = underCrosshairMethod.GetParameters();
                var tOutRoot = ps[0].ParameterType.IsByRef ? ps[0].ParameterType.GetElementType()! : ps[0].ParameterType;
                var tOutType = ps[1].ParameterType.IsByRef ? ps[1].ParameterType.GetElementType()! : ps[1].ParameterType;
                var vRoot = Expression.Variable(tOutRoot, "root");
                var vType = Expression.Variable(tOutType, "type");
                var call = Expression.Call(underCrosshairMethod, vRoot, vType);
                var body = Expression.Condition(call, Expression.Convert(vType, typeof(int)), Expression.Constant(0));
                GetCrosshairTargetType = Expression.Lambda<Func<int>>(Expression.Block(new[] { vRoot, vType }, body)).Compile();
            }
        }

        static Func<T?> StaticRefGetter<T>(FieldInfo f) where T : class
            => Expression.Lambda<Func<T?>>(Expression.Convert(Expression.Field(null, f), typeof(T))).Compile();

        static Func<T> StaticValGetter<T>(FieldInfo f)
            => Expression.Lambda<Func<T>>(Expression.Field(null, f)).Compile();

        static Action<T> StaticSetter<T>(FieldInfo f)
        {
            var v = Expression.Parameter(typeof(T), "v");
            return Expression.Lambda<Action<T>>(Expression.Assign(Expression.Field(null, f), v), v).Compile();
        }

        static Func<object, T?> InstanceRefGetter<T>(Type owner, FieldInfo f) where T : class
        {
            var p = Expression.Parameter(typeof(object), "o");
            return Expression.Lambda<Func<object, T?>>(
                Expression.Convert(Expression.Field(Expression.Convert(p, owner), f), typeof(T)), p).Compile();
        }

        static Func<object, T> InstanceValGetter<T>(Type owner, FieldInfo f)
        {
            var p = Expression.Parameter(typeof(object), "o");
            return Expression.Lambda<Func<object, T>>(
                Expression.Field(Expression.Convert(p, owner), f), p).Compile();
        }

        static Action<object, T> InstanceSetter<T>(Type owner, FieldInfo f)
        {
            var p = Expression.Parameter(typeof(object), "o");
            var v = Expression.Parameter(typeof(T), "v");
            return Expression.Lambda<Action<object, T>>(
                Expression.Assign(Expression.Field(Expression.Convert(p, owner), f), v), p, v).Compile();
        }

        internal object? RecordOf(int kind)
        {
            var pf = GetPlacementFile();
            if (pf == null) return null;
            return kind == KindRadio ? GetRadioRecord(pf) : kind == KindBox ? GetBoxRecord(pf) : null;
        }
    }

    sealed class LiveMount
    {
        internal readonly int Kind;
        internal R4TraderMountPose Pose;
        internal GameObject? Root;
        internal int SupportId;
        internal GameObject? SupportRoot;
        internal string? PendingDepartureScene;

        internal LiveMount(int kind, R4TraderMountPose pose)
        {
            Kind = kind;
            Pose = pose;
        }
    }

    static readonly R4Presentation Guard = new("可移动商人设备兼容");
    static Binding? bound;
    static LiveMount? radioMount, boxMount;
    static int droppingKind;
    static float nextAuditAt;
    static bool assemblyPresent;
    static bool lastRadioTemplateReady;
    static int applyRetryBudget;

    internal static bool IsActive => bound != null && Guard.Ready;
    internal static bool HasAnyMounted => radioMount != null || boxMount != null;

    internal static void Install(HarmonyLib.Harmony harmony)
    {
        bound = null;
        ResetRuntime();
        var asm = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, "TraderMoving", StringComparison.Ordinal));
        assemblyPresent = asm != null;
        if (asm == null) return;

        var tCarryState = asm.GetType("TraderMoving.CarryState", true)!;
        var tWorld = asm.GetType("TraderMoving.World", true)!;
        var tModMain = asm.GetType("TraderMoving.ModMain", true)!;

        var dropAt = tCarryState.GetMethod("DropAt", AnyMember, null, new[] { typeof(Vector3), typeof(float) }, null)
            ?? throw new MissingMethodException("TraderMoving.CarryState", "DropAt");
        var tryPickUp = tCarryState.GetMethods(AnyMember)
            .FirstOrDefault(m => m.Name == "TryPickUp" && m.GetParameters().Length == 2)
            ?? throw new MissingMethodException("TraderMoving.CarryState", "TryPickUp");
        var worldApply = tWorld.GetMethod("Apply", AnyMember, null, Type.EmptyTypes, null)
            ?? throw new MissingMethodException("TraderMoving.World", "Apply");
        var resetAll = tWorld.GetMethod("ResetAll", AnyMember, null, Type.EmptyTypes, null)
            ?? throw new MissingMethodException("TraderMoving.World", "ResetAll");
        var hookUpTrade = tWorld.GetMethod("HookUpTrade", AnyMember, null, Type.EmptyTypes, null)
            ?? throw new MissingMethodException("TraderMoving.World", "HookUpTrade");

        harmony.Patch(dropAt,
            prefix: new HarmonyMethod(typeof(R4TraderMoving), nameof(BeforeDropAt)),
            postfix: new HarmonyMethod(typeof(R4TraderMoving), nameof(AfterDropAt)),
            finalizer: new HarmonyMethod(typeof(R4TraderMoving), nameof(EndDropAt)));
        harmony.Patch(tryPickUp,
            prefix: new HarmonyMethod(typeof(R4TraderMoving), nameof(BeforeTryPickUp)),
            postfix: new HarmonyMethod(typeof(R4TraderMoving), nameof(AfterTryPickUp)));
        harmony.Patch(worldApply,
            prefix: new HarmonyMethod(typeof(R4TraderMoving), nameof(BeforeWorldApply)),
            postfix: new HarmonyMethod(typeof(R4TraderMoving), nameof(AfterWorldApply)));
        harmony.Patch(resetAll,
            postfix: new HarmonyMethod(typeof(R4TraderMoving), nameof(AfterResetAll)));
        harmony.Patch(hookUpTrade,
            postfix: new HarmonyMethod(typeof(R4TraderMoving), nameof(AfterHookUpTrade)));

        if (tModMain.GetMethod("BusyElsewhere", AnyMember, null, Type.EmptyTypes, null) is { ReturnType: var rtBusy } mBusyElsewhere && rtBusy == typeof(bool))
        {
            harmony.Patch(mBusyElsewhere,
                postfix: new HarmonyMethod(typeof(R4TraderMoving), nameof(AfterBusyElsewhere)));
        }
        if (tWorld.GetMethod("DestroyOwn", AnyMember, null, new[] { typeof(GameObject).MakeByRefType() }, null) is { } mDestroyOwn)
        {
            harmony.Patch(mDestroyOwn,
                prefix: new HarmonyMethod(typeof(R4TraderMoving), nameof(BeforeDestroyOwn)));
        }

        // Bind delegates after patching so calls like b.HookUpTrade() and b.WorldApply() always traverse our patches.
        var b = new Binding(asm);
        bound = b;
        MelonLogger.Msg("[TTAirship] 已启用 TraderMoving 兼容（艇上无线电与交易箱随船航行/召唤）。");
    }

    internal static void ResetRuntime()
    {
        radioMount = null;
        boxMount = null;
        droppingKind = KindNone;
        nextAuditAt = 0f;
        lastRadioTemplateReady = false;
        applyRetryBudget = 0;
    }

    internal static void NotifySupportChanged() => nextAuditAt = 0f;

    static LiveMount? GetMount(int kind) => kind == KindRadio ? radioMount : kind == KindBox ? boxMount : null;
    static void SetMount(int kind, LiveMount? m)
    {
        if (kind == KindRadio) radioMount = m;
        else if (kind == KindBox) boxMount = m;
    }

    static void WriteVec3(ref float[] arr, Vector3 v)
    {
        if (arr is { Length: 3 })
        {
            arr[0] = v.x;
            arr[1] = v.y;
            arr[2] = v.z;
        }
        else
        {
            arr = A(v);
        }
    }

    static float NormalizeYaw(float yaw)
    {
        yaw %= 360f;
        if (yaw < 0f) yaw += 360f;
        return yaw;
    }

    static Quaternion IntrinsicRadioTilt(Binding b, object record)
    {
        var originRot = b.GetOriginRot(record);
        if (originRot.x == 0f && originRot.y == 0f && originRot.z == 0f && originRot.w == 0f)
            return Quaternion.identity;
        var flatOrigin = Quaternion.Euler(0f, originRot.eulerAngles.y, 0f);
        return Quaternion.Inverse(flatOrigin) * originRot;
    }

    static Quaternion ComputeVisualRotation(Binding b, int kind, object record, Quaternion hullRot, float localYaw)
    {
        var baseRot = hullRot * Quaternion.Euler(0f, localYaw, 0f);
        return kind == KindRadio ? baseRot * IntrinsicRadioTilt(b, record) : baseRot;
    }

    static GameObject? ResolveLiveObject(Binding b, int kind, object record)
    {
        if (kind == KindRadio)
        {
            if (b.GetAsReal(record))
                return b.FindVanillaRadio(record);
            return b.GetRadioObj();
        }
        if (kind == KindBox)
            return b.GetBoxObj();
        return null;
    }

    static void AfterBusyElsewhere(ref bool __result)
    {
        if (!__result && Mod.IsBusyWithAirshipInteraction)
            __result = true;
    }

    static void AfterHookUpTrade()
    {
        if (!IsActive) return;
        try
        {
            var boxGo = bound!.GetBoxObj();
            if (boxGo == null) return;
            var eb = boxGo.GetComponentInChildren<ExchangeBox>(true);
            if (eb == null) return;
            var tm = GameManager.GetTraderManager();
            var trade = tm != null ? tm.GetActiveTrade() : null;
            if (trade != null &&
                string.Equals(trade.m_ExchangeBoxScene, GameManager.m_ActiveScene, StringComparison.Ordinal) &&
                trade.m_TradeState == ActiveTradeState.State.Closed)
            {
                eb.SetLocked(true);
            }
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    static void BeforeDestroyOwn(ref GameObject? __0)
    {
        if (__0 != null && __0.activeSelf)
            __0.SetActive(false);
    }

    static void DeactivateCondemnedTraderObject(Binding? b, GameObject? oldRoot)
    {
        if (oldRoot == null || !oldRoot.activeSelf) return;
        if (oldRoot.name is not ("TraderMoving_Radio" or "TraderMoving_Box")) return;
        if (b != null && (oldRoot == b.GetRadioObj() || oldRoot == b.GetBoxObj())) return;
        oldRoot.SetActive(false);
    }

    static void DetachMountAndNotifyDependents(int kind, Bounds? preCapturedBounds = null)
    {
        var b = bound;
        var prev = GetMount(kind);
        var prevRoot = prev?.Root;
        var prevBounds = preCapturedBounds ?? (prevRoot != null ? Mod.TryGetTraderObjectBounds(prevRoot) : null);
        SetMount(kind, null);
        nextAuditAt = 0f;

        if (prevRoot != null)
        {
            DeactivateCondemnedTraderObject(b, prevRoot);
            Physics.SyncTransforms();
            Mod.NotifyExternalSurfaceDetached(prevRoot, prevBounds);
        }

        int siblingKind = kind == KindRadio ? KindBox : kind == KindBox ? KindRadio : KindNone;
        var sibling = GetMount(siblingKind);
        if (sibling != null && sibling.Pose.SupportTraderKind == kind &&
            b != null && Mod.TraderMountedShip is { Root: not null } hull)
        {
            AuditSupportIntegrity(b, hull, Mod.TraderActiveRegion, sibling);
        }
    }

    static void BeforeDropAt(out (int Kind, GameObject? PrevRoot, Bounds? PrevBounds) __state)
    {
        __state = (KindNone, null, null);
        if (!IsActive) return;
        try
        {
            int kind = bound!.GetCarryKind();
            if (kind is KindRadio or KindBox)
            {
                var prev = GetMount(kind);
                var prevRoot = prev?.Root;
                __state = (kind, prevRoot, prevRoot != null ? Mod.TryGetTraderObjectBounds(prevRoot) : null);
                droppingKind = kind;
                SetMount(kind, null);
            }
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    static Exception? EndDropAt(Exception? __exception)
    {
        droppingKind = KindNone;
        return __exception;
    }

    static void AfterDropAt(Vector3 __0, float __1, (int Kind, GameObject? PrevRoot, Bounds? PrevBounds) __state)
    {
        if (!IsActive || __state.Kind is not (KindRadio or KindBox)) return;
        try
        {
            int kind = __state.Kind;
            var b = bound!;
            var rec = b.RecordOf(kind);
            if (rec == null || !b.GetTaken(rec) || b.GetCarrying(rec) || !b.GetPlaced(rec)) return;
            var hull = Mod.TraderCabinReadyShip;
            if (hull?.Root == null)
            {
                SetMount(kind, null);
                if (__state.PrevRoot != null)
                {
                    DeactivateCondemnedTraderObject(b, __state.PrevRoot);
                    Physics.SyncTransforms();
                    Mod.NotifyExternalSurfaceDetached(__state.PrevRoot, __state.PrevBounds);
                }
                return;
            }
            var liveGo = ResolveLiveObject(b, kind, rec);
            if (__state.PrevRoot != null && __state.PrevRoot != liveGo)
                DeactivateCondemnedTraderObject(b, __state.PrevRoot);
            if ((__state.PrevRoot != null && __state.PrevRoot != liveGo) || (liveGo != null && liveGo.activeInHierarchy))
                Physics.SyncTransforms();
            if (TryBuildAboardMount(hull, kind, __0, __1, liveGo, out var mount))
            {
                SetMount(kind, mount);
                ApplyMountToLiveAndRecord(b, hull, Mod.TraderActiveRegion, mount, rec, retargetTrade: false);
                Physics.SyncTransforms();
                Mod.PurgeAirshipFromSceneSdf();
            }
            else
            {
                SetMount(kind, null);
            }

            if (__state.PrevRoot != null)
                Mod.NotifyExternalSurfaceDetached(__state.PrevRoot, __state.PrevBounds);
            int siblingKind = kind == KindRadio ? KindBox : KindRadio;
            var sibling = GetMount(siblingKind);
            if (sibling != null && sibling.Pose.SupportTraderKind == kind)
                AuditSupportIntegrity(b, hull, Mod.TraderActiveRegion, sibling);
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    static void BeforeTryPickUp(GameObject? __0, out Bounds? __state)
    {
        __state = __0 != null ? Mod.TryGetTraderObjectBounds(__0) : null;
    }

    static void AfterTryPickUp(bool __result, Bounds? __state)
    {
        if (!__result || !IsActive) return;
        try
        {
            int kind = bound!.GetCarryKind();
            if (kind is KindRadio or KindBox)
                DetachMountAndNotifyDependents(kind, __state);
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    static void AfterResetAll()
    {
        var b = bound;
        if (b != null)
        {
            try
            {
                // TraderMoving.World.ResetAll() returns early without clearing SaveData when an active trade blocks reset.
                var rRec = b.RecordOf(KindRadio);
                var bRec = b.RecordOf(KindBox);
                if ((rRec != null && b.GetTaken(rRec)) || (bRec != null && b.GetTaken(bRec)))
                    return;
            }
            catch { }
        }
        var rRoot = radioMount?.Root;
        var rBounds = rRoot != null ? Mod.TryGetTraderObjectBounds(rRoot) : null;
        var bRoot = boxMount?.Root;
        var bBounds = bRoot != null ? Mod.TryGetTraderObjectBounds(bRoot) : null;
        ResetRuntime();
        DeactivateCondemnedTraderObject(b, rRoot);
        DeactivateCondemnedTraderObject(b, bRoot);
        if (rRoot != null || bRoot != null) Physics.SyncTransforms();
        if (rRoot != null) Mod.NotifyExternalSurfaceDetached(rRoot, rBounds);
        if (bRoot != null) Mod.NotifyExternalSurfaceDetached(bRoot, bBounds);
    }

    static void BeforeWorldApply()
    {
        if (!IsActive || droppingKind != KindNone) return;
        try
        {
            var b = bound!;
            b.LoadIfNewSession();
            string activeScene = GameManager.m_ActiveScene ?? "";
            if (string.IsNullOrEmpty(activeScene)) return;

            var hull = Mod.TraderMountedShip;
            if (hull?.Root != null && Mod.TraderActiveRegion == activeScene)
            {
                if (boxMount?.Pose.SupportTraderKind == KindRadio)
                {
                    PrepareRecordBeforeApply(b, hull, activeScene, radioMount);
                    PrepareRecordBeforeApply(b, hull, activeScene, boxMount);
                }
                else
                {
                    PrepareRecordBeforeApply(b, hull, activeScene, boxMount);
                    PrepareRecordBeforeApply(b, hull, activeScene, radioMount);
                }
                return;
            }

            if (Mod.TryGetRemoteShipTraderMounts(activeScene, out string remoteRegion, out var remoteState) &&
                !string.IsNullOrEmpty(remoteRegion))
            {
                RedirectRemoteRecordIfStale(b, KindRadio, remoteState.Radio, activeScene, remoteRegion);
                RedirectRemoteRecordIfStale(b, KindBox, remoteState.Box, activeScene, remoteRegion);
            }
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    static void RedirectRemoteRecordIfStale(Binding b, int kind, R4TraderMountPose? remotePose, string activeScene, string remoteRegion)
    {
        if (remotePose == null || !remotePose.Valid) return;
        var rec = b.RecordOf(kind);
        if (rec == null || !b.GetTaken(rec) || b.GetCarrying(rec) || !b.GetPlaced(rec)) return;
        if (!string.Equals(b.GetScene(rec), activeScene, StringComparison.Ordinal)) return;
        b.SetScene(rec, remoteRegion);
        if (kind == KindRadio && b.GetAsReal(rec))
            b.SetAsReal(rec, false);
    }

    static void PrepareRecordBeforeApply(Binding b, AirshipAsset hull, string activeScene, LiveMount? mount)
    {
        if (mount == null) return;
        var rec = b.RecordOf(mount.Kind);
        if (rec == null || !b.GetTaken(rec) || b.GetCarrying(rec))
        {
            SetMount(mount.Kind, null);
            return;
        }
        RefreshMountFromSupportIfPresent(hull, mount);
        Mod.GetTraderPersistHullPose(hull, out var persistPos, out var persistRot);
        var worldPos = persistPos + persistRot * V(mount.Pose.Position);
        float worldYaw = NormalizeYaw(persistRot.eulerAngles.y + mount.Pose.Yaw);
        string prevScene = b.GetScene(rec) ?? "";

        if (mount.Kind == KindRadio && b.GetAsReal(rec) && b.FindVanillaRadio(rec) == null)
            b.SetAsReal(rec, false);

        b.SetPlaced(rec, true);
        b.SetPlaceValues(rec, activeScene, worldPos, worldYaw);

        if (mount.Kind == KindBox)
            RetargetMountedBoxTradeIfNeeded(b, rec, prevScene, mount.PendingDepartureScene, activeScene, invokeHook: false);
        mount.PendingDepartureScene = null;
    }

    static void AfterWorldApply()
    {
        if (!IsActive || droppingKind != KindNone) return;
        try
        {
            var hull = Mod.TraderMountedShip;
            string activeScene = GameManager.m_ActiveScene ?? "";
            if (hull?.Root == null || string.IsNullOrEmpty(activeScene) || Mod.TraderActiveRegion != activeScene) return;

            var b = bound!;
            bool changedObj;
            if (boxMount?.Pose.SupportTraderKind == KindRadio)
            {
                changedObj = SyncLiveAfterApply(b, hull, activeScene, radioMount);
                changedObj |= SyncLiveAfterApply(b, hull, activeScene, boxMount);
            }
            else
            {
                changedObj = SyncLiveAfterApply(b, hull, activeScene, boxMount);
                changedObj |= SyncLiveAfterApply(b, hull, activeScene, radioMount);
            }
            if (changedObj)
                Mod.PurgeAirshipFromSceneSdf();
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    static bool SyncLiveAfterApply(Binding b, AirshipAsset hull, string activeScene, LiveMount? mount)
    {
        if (mount == null) return false;
        var rec = b.RecordOf(mount.Kind);
        if (rec == null || !b.GetTaken(rec) || b.GetCarrying(rec))
        {
            SetMount(mount.Kind, null);
            return false;
        }
        var prevRoot = mount.Root;
        ApplyMountToLiveAndRecord(b, hull, activeScene, mount, rec, retargetTrade: true);
        bool spawnedNew = mount.Root != null && mount.Root != prevRoot;
        if (prevRoot != null && prevRoot != mount.Root)
            DeactivateCondemnedTraderObject(b, prevRoot);
        if (spawnedNew || (prevRoot != null && prevRoot != mount.Root))
            Physics.SyncTransforms();
        return spawnedNew;
    }

    static void ApplyMountToLiveAndRecord(Binding b, AirshipAsset hull, string activeScene, LiveMount mount, object rec, bool retargetTrade)
    {
        RefreshMountFromSupportIfPresent(hull, mount);
        var hullTr = hull.Root.transform;
        var localPos = V(mount.Pose.Position);
        var liveWorldPos = hullTr.TransformPoint(localPos);
        var visualRot = ComputeVisualRotation(b, mount.Kind, rec, hullTr.rotation, mount.Pose.Yaw);

        Mod.GetTraderPersistHullPose(hull, out var persistPos, out var persistRot);
        var persistWorldPos = persistPos + persistRot * localPos;
        float persistWorldYaw = NormalizeYaw(persistRot.eulerAngles.y + mount.Pose.Yaw);

        string prevScene = b.GetScene(rec) ?? "";
        if (!string.IsNullOrEmpty(activeScene))
        {
            b.SetPlaced(rec, true);
            b.SetPlaceValues(rec, activeScene, persistWorldPos, persistWorldYaw);
        }
        else
        {
            b.SetWorldPoseValues(rec, persistWorldPos, persistWorldYaw);
        }

        var live = ResolveLiveObject(b, mount.Kind, rec);
        mount.Root = live;
        if (live != null && live.activeInHierarchy)
            live.transform.SetPositionAndRotation(liveWorldPos, visualRot);

        if (retargetTrade && mount.Kind == KindBox && !string.IsNullOrEmpty(activeScene))
        {
            RetargetMountedBoxTradeIfNeeded(b, rec, prevScene, mount.PendingDepartureScene, activeScene, invokeHook: true);
            mount.PendingDepartureScene = null;
        }
    }

    static void RetargetMountedBoxTradeIfNeeded(Binding b, object boxRec, string prevBoxScene, string? departureScene, string activeScene, bool invokeHook)
    {
        if (string.IsNullOrEmpty(activeScene)) return;
        var settings = b.GetSettings();
        if (settings != null && (!b.GetEnableBox(settings) || !b.GetDeliverToMovedBox(settings))) return;

        var tm = GameManager.GetTraderManager();
        var trade = tm != null ? tm.GetActiveTrade() : null;
        if (trade == null) return;

        string currentTradeScene = trade.m_ExchangeBoxScene ?? "";
        if (string.Equals(currentTradeScene, activeScene, StringComparison.Ordinal))
        {
            if (invokeHook) b.HookUpTrade();
            return;
        }

        string originActive = b.GetOriginActiveScene(boxRec) ?? "";
        bool matchesMovedBox =
            (!string.IsNullOrEmpty(prevBoxScene) && string.Equals(currentTradeScene, prevBoxScene, StringComparison.Ordinal))
            || (!string.IsNullOrEmpty(departureScene) && string.Equals(currentTradeScene, departureScene, StringComparison.Ordinal))
            || (!string.IsNullOrEmpty(originActive) && string.Equals(currentTradeScene, originActive, StringComparison.Ordinal));

        if (!matchesMovedBox) return;

        trade.m_ExchangeBoxScene = activeScene;
        MelonLogger.Msg($"[TTAirship] 交易箱随飞艇抵达 {activeScene}，已同步当前商人订单交货地点（原为 {currentTradeScene}）。");
        if (invokeHook) b.HookUpTrade();
    }

    static bool TryBuildAboardMount(AirshipAsset hull, int kind, Vector3 worldPos, float worldYaw, GameObject? liveGo, out LiveMount mount)
    {
        mount = null!;
        var hullTr = hull.Root.transform;
        var localPos = hullTr.InverseTransformPoint(worldPos);
        var envelope = R4CabinShape.Envelope;
        envelope.Expand(new Vector3(9f, 4f, 5f));
        if (!envelope.Contains(localPos)) return false;

        R4CabinShape.Prepare(hull.Data);
        bool inCabin = R4CabinShape.ContainsCabinCargo(localPos);
        GameObject? supportRoot = null;
        R4CargoKey? supportKey = null;
        int supportId = 0;
        int supportTraderKind = KindNone;

        if (Mod.TryProbeTraderFloorSupport(liveGo, worldPos, out bool aboardSupport, out supportRoot, out supportKey, out supportId, out supportTraderKind))
        {
            if (!aboardSupport) return false;
            if (supportTraderKind == kind) supportTraderKind = KindNone;
        }
        else if (!inCabin)
        {
            return false;
        }

        float localYaw = Mathf.DeltaAngle(hullTr.eulerAngles.y, worldYaw);
        var pose = new R4TraderMountPose
        {
            Position = A(localPos),
            Yaw = localYaw
        };
        if (supportTraderKind is KindRadio or KindBox &&
            GetMount(supportTraderKind) is { Pose.SupportTraderKind: var parentTraderKind, Root: { activeInHierarchy: true } traderSupRoot } &&
            parentTraderKind != kind)
        {
            pose.SupportTraderKind = supportTraderKind;
            pose.SupportOffset = A(traderSupRoot.transform.InverseTransformPoint(worldPos));
            pose.SupportYaw = Mathf.DeltaAngle(traderSupRoot.transform.eulerAngles.y, worldYaw);
        }
        else if (supportRoot != null && supportKey != null)
        {
            pose.SupportKey = supportKey.Copy();
            pose.SupportOffset = A(supportRoot.transform.InverseTransformPoint(worldPos));
            pose.SupportYaw = Mathf.DeltaAngle(supportRoot.transform.eulerAngles.y, worldYaw);
        }

        mount = new LiveMount(kind, pose)
        {
            Root = liveGo,
            SupportRoot = supportRoot,
            SupportId = supportId
        };
        return true;
    }

    static bool RefreshMountFromSupportIfPresent(AirshipAsset hull, LiveMount mount)
    {
        if (mount.Pose.SupportOffset is not { Length: 3 } offset) return false;

        Transform? supTr = null;
        if (mount.Pose.SupportTraderKind is KindRadio or KindBox && mount.Pose.SupportTraderKind != mount.Kind)
        {
            var traderSup = GetMount(mount.Pose.SupportTraderKind);
            if (traderSup?.Root != null && traderSup.Root.activeInHierarchy)
                supTr = traderSup.Root.transform;
            else
                return false;
        }
        else if (mount.Pose.SupportKey != null)
        {
            if (mount.SupportRoot == null || !Mod.IsActiveDeckSupport(mount.SupportId, mount.SupportRoot))
            {
                if (Mod.TryResolveDeckSupportByKey(mount.Pose.SupportKey, out var resolvedRoot, out int resolvedId))
                {
                    mount.SupportRoot = resolvedRoot;
                    mount.SupportId = resolvedId;
                }
                else return false;
            }
            if (mount.SupportRoot == null || !mount.SupportRoot.activeInHierarchy || Mod.IsDeckItemHeld(mount.SupportId))
                return false;
            supTr = mount.SupportRoot.transform;
        }
        else
        {
            return false;
        }

        var hullTr = hull.Root.transform;
        var worldPos = supTr.TransformPoint(V(offset));
        float worldYaw = supTr.eulerAngles.y + mount.Pose.SupportYaw;
        var newLocal = hullTr.InverseTransformPoint(worldPos);
        float newYaw = Mathf.DeltaAngle(hullTr.eulerAngles.y, worldYaw);

        var oldLocal = mount.Pose.Position is { Length: 3 } ? V(mount.Pose.Position) : newLocal;
        bool moved = (newLocal - oldLocal).sqrMagnitude > 1e-8f || Mathf.Abs(Mathf.DeltaAngle(mount.Pose.Yaw, newYaw)) > .005f;
        var posArr = mount.Pose.Position;
        WriteVec3(ref posArr, newLocal);
        mount.Pose.Position = posArr;
        mount.Pose.Yaw = newYaw;
        return moved;
    }

    static void AuditSupportIntegrity(Binding b, AirshipAsset hull, string activeScene, LiveMount? mount)
    {
        if (mount == null) return;
        bool hasTraderSupport = mount.Pose.SupportTraderKind is KindRadio or KindBox && mount.Pose.SupportTraderKind != mount.Kind;
        bool hasDeckSupport = mount.Pose.SupportKey != null;
        if (!hasTraderSupport && !hasDeckSupport) return;

        var rec = b.RecordOf(mount.Kind);
        if (rec == null || !b.GetTaken(rec) || b.GetCarrying(rec))
        {
            SetMount(mount.Kind, null);
            return;
        }

        if (hasTraderSupport)
        {
            var supMount = GetMount(mount.Pose.SupportTraderKind);
            if (supMount != null)
            {
                if (supMount.Root != null && supMount.Root.activeInHierarchy)
                {
                    if (RefreshMountFromSupportIfPresent(hull, mount))
                    {
                        var movedRoot = mount.Root;
                        var movedPrevBounds = movedRoot != null ? Mod.TryGetTraderObjectBounds(movedRoot) : null;
                        ApplyMountToLiveAndRecord(b, hull, activeScene, mount, rec, retargetTrade: false);
                        Physics.SyncTransforms();
                        if (movedRoot != null) Mod.NotifyExternalSurfaceDetached(movedRoot, movedPrevBounds);
                    }
                }
                return;
            }
        }
        else if (hasDeckSupport)
        {
            if (Mod.HasPendingCargoKey(mount.Pose.SupportKey!)) return;

            if (mount.SupportRoot == null || !Mod.IsActiveDeckSupport(mount.SupportId, mount.SupportRoot))
            {
                if (Mod.TryResolveDeckSupportByKey(mount.Pose.SupportKey!, out var resolvedRoot, out int resolvedId))
                {
                    mount.SupportRoot = resolvedRoot;
                    mount.SupportId = resolvedId;
                }
            }

            if (mount.SupportRoot != null && Mod.IsActiveDeckSupport(mount.SupportId, mount.SupportRoot))
            {
                if (Mod.IsDeckItemHeld(mount.SupportId)) return;
                bool moved = RefreshMountFromSupportIfPresent(hull, mount);
                if (!moved && mount.Root != null && mount.Root.activeInHierarchy)
                {
                    var expectedWorld = hull.Root.transform.TransformPoint(V(mount.Pose.Position));
                    moved = (mount.Root.transform.position - expectedWorld).sqrMagnitude > 1e-6f;
                }
                if (moved)
                {
                    var movedRoot = mount.Root;
                    var movedPrevBounds = movedRoot != null ? Mod.TryGetTraderObjectBounds(movedRoot) : null;
                    ApplyMountToLiveAndRecord(b, hull, activeScene, mount, rec, retargetTrade: false);
                    Physics.SyncTransforms();
                    if (movedRoot != null) Mod.NotifyExternalSurfaceDetached(movedRoot, movedPrevBounds);
                }
                return;
            }
        }

        // The supporting table/cabinet/box was removed or stowed: drop cleanly onto the cabin surface below.
        var prevRoot = mount.Root;
        var prevBounds = prevRoot != null ? Mod.TryGetTraderObjectBounds(prevRoot) : null;
        mount.SupportRoot = null;
        mount.SupportId = 0;
        mount.Pose.SupportKey = null;
        mount.Pose.SupportTraderKind = KindNone;
        mount.Pose.SupportOffset = null;
        mount.Pose.SupportYaw = 0f;

        var hullTr = hull.Root.transform;
        var currentWorld = hullTr.TransformPoint(V(mount.Pose.Position));
        if (Mod.TrySettleTraderItemToFloor(mount.Root, currentWorld, out var landedWorld, out bool landedAboard, out var nextSupRoot, out var nextSupKey, out int nextSupId, out int nextTraderKind))
        {
            if (!landedAboard)
            {
                float worldYaw = NormalizeYaw(hullTr.eulerAngles.y + mount.Pose.Yaw);
                b.SetPlaceValues(rec, activeScene, landedWorld, worldYaw);
                if (mount.Root != null)
                    mount.Root.transform.position = landedWorld;
                SetMount(mount.Kind, null);
                if (prevRoot != null) Mod.NotifyExternalSurfaceDetached(prevRoot, prevBounds);
                return;
            }

            var posArr = mount.Pose.Position;
            WriteVec3(ref posArr, hullTr.InverseTransformPoint(landedWorld));
            mount.Pose.Position = posArr;
            float landedWorldYaw = NormalizeYaw(hullTr.eulerAngles.y + mount.Pose.Yaw);
            if (nextTraderKind is KindRadio or KindBox && nextTraderKind != mount.Kind &&
                GetMount(nextTraderKind) is { Pose.SupportTraderKind: var nextParentKind, Root: { activeInHierarchy: true } nextTraderRoot } &&
                nextParentKind != mount.Kind)
            {
                mount.Pose.SupportTraderKind = nextTraderKind;
                mount.Pose.SupportOffset = A(nextTraderRoot.transform.InverseTransformPoint(landedWorld));
                mount.Pose.SupportYaw = Mathf.DeltaAngle(nextTraderRoot.transform.eulerAngles.y, landedWorldYaw);
            }
            else if (nextSupRoot != null && nextSupKey != null)
            {
                mount.SupportRoot = nextSupRoot;
                mount.SupportId = nextSupId;
                mount.Pose.SupportKey = nextSupKey.Copy();
                mount.Pose.SupportOffset = A(nextSupRoot.transform.InverseTransformPoint(landedWorld));
                mount.Pose.SupportYaw = Mathf.DeltaAngle(nextSupRoot.transform.eulerAngles.y, landedWorldYaw);
            }

            ApplyMountToLiveAndRecord(b, hull, activeScene, mount, rec, retargetTrade: false);
            Physics.SyncTransforms();
            if (prevRoot != null) Mod.NotifyExternalSurfaceDetached(prevRoot, prevBounds);
        }
    }

    internal static void CarryWithHull(AirshipAsset? hull)
    {
        if (!IsActive || !HasAnyMounted || hull?.Root == null) return;
        try
        {
            var b = bound!;
            var hullTr = hull.Root.transform;
            var hullRot = hullTr.rotation;
            Mod.GetTraderPersistHullPose(hull, out var persistPos, out var persistRot);
            float persistYaw = persistRot.eulerAngles.y;

            if (boxMount?.Pose.SupportTraderKind == KindRadio)
            {
                CarrySingle(b, hull, hullTr, hullRot, persistPos, persistRot, persistYaw, radioMount);
                CarrySingle(b, hull, hullTr, hullRot, persistPos, persistRot, persistYaw, boxMount);
            }
            else
            {
                CarrySingle(b, hull, hullTr, hullRot, persistPos, persistRot, persistYaw, boxMount);
                CarrySingle(b, hull, hullTr, hullRot, persistPos, persistRot, persistYaw, radioMount);
            }
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    static void CarrySingle(Binding b, AirshipAsset hull, Transform hullTr, Quaternion hullRot,
        Vector3 persistHullPos, Quaternion persistHullRot, float persistHullYaw, LiveMount? mount)
    {
        if (mount == null) return;
        var rec = b.RecordOf(mount.Kind);
        if (rec == null || !b.GetTaken(rec) || b.GetCarrying(rec))
        {
            SetMount(mount.Kind, null);
            return;
        }
        RefreshMountFromSupportIfPresent(hull, mount);
        var localPos = V(mount.Pose.Position);
        var liveWorldPos = hullTr.TransformPoint(localPos);
        var persistWorldPos = persistHullPos + persistHullRot * localPos;
        float persistWorldYaw = NormalizeYaw(persistHullYaw + mount.Pose.Yaw);
        b.SetWorldPoseValues(rec, persistWorldPos, persistWorldYaw);

        var live = mount.Root;
        // Avoid calling FindVanillaRadio (Resources.FindObjectsOfTypeAll) on the per-frame flight hot path;
        // GetRadioObj / GetBoxObj are O(1) static field reads, while asReal is refreshed in 0.8s Tick / WorldApply.
        if ((live == null || !live.activeInHierarchy) && !b.GetAsReal(rec))
        {
            live = ResolveLiveObject(b, mount.Kind, rec);
            mount.Root = live;
        }
        if (live != null && live.activeInHierarchy)
        {
            var visualRot = ComputeVisualRotation(b, mount.Kind, rec, hullRot, mount.Pose.Yaw);
            live.transform.SetPositionAndRotation(liveWorldPos, visualRot);
        }
    }

    internal static void CarrySettlingPreview(Vector3 oldShipPos, Quaternion oldShipRot, Vector3 nextShipPos, Quaternion nextShipRot)
    {
        if (!IsActive) return;
        try
        {
            var b = bound!;
            if (!b.GetPlacementBusy()) return;

            var preview = b.GetPreviewObj();
            var pm = GameManager.GetPlayerManagerComponent();
            if (preview != null && pm?.m_ObjectToPlace == preview) return;

            bool confirmed = b.GetPlacementPlaced != null
                ? b.GetPlacementPlaced()
                : (preview != null && b.GetPlacementStartPos != null &&
                   (preview.transform.position - b.GetPlacementStartPos()).sqrMagnitude > .0001f);
            if (!confirmed) return;

            var invOld = Quaternion.Inverse(oldShipRot);
            var rotDelta = nextShipRot * invOld;
            float yawDelta = Mathf.DeltaAngle(oldShipRot.eulerAngles.y, nextShipRot.eulerAngles.y);
            var envelope = R4CabinShape.Envelope;
            envelope.Expand(new Vector3(9f, 4f, 5f));

            if (preview != null)
            {
                var tr = preview.transform;
                var localPos = invOld * (tr.position - oldShipPos);
                if (envelope.Contains(localPos))
                    tr.SetPositionAndRotation(nextShipPos + nextShipRot * localPos, rotDelta * tr.rotation);
            }

            if (b.GetPlacementPos != null && b.SetPlacementPos != null)
            {
                var savedPos = b.GetPlacementPos();
                var localSaved = invOld * (savedPos - oldShipPos);
                if (envelope.Contains(localSaved))
                {
                    b.SetPlacementPos(nextShipPos + nextShipRot * localSaved);
                    if (b.GetPlacementYaw != null && b.SetPlacementYaw != null && Mathf.Abs(yawDelta) > 1e-5f)
                        b.SetPlacementYaw(NormalizeYaw(b.GetPlacementYaw() + yawDelta));
                }
            }
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    internal static void AdoptUnclaimedCabinItems(AirshipAsset? hull, string activeScene)
    {
        if (!IsActive || hull?.Root == null || string.IsNullOrEmpty(activeScene)) return;
        try
        {
            var b = bound!;
            b.LoadIfNewSession();
            // Adopt bottom items (such as box on floor) before items potentially stacked on top of them.
            if (boxMount == null) TryAdoptExisting(b, hull, activeScene, KindBox);
            if (radioMount == null) TryAdoptExisting(b, hull, activeScene, KindRadio);
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    static void TryAdoptExisting(Binding b, AirshipAsset hull, string activeScene, int kind)
    {
        var rec = b.RecordOf(kind);
        if (rec == null || !b.GetTaken(rec) || b.GetCarrying(rec) || !b.GetPlaced(rec)) return;
        if (!string.Equals(b.GetScene(rec), activeScene, StringComparison.Ordinal)) return;

        var live = ResolveLiveObject(b, kind, rec);
        if (live != null && live.activeInHierarchy)
            Physics.SyncTransforms();
        var worldPos = live != null && live.activeInHierarchy ? live.transform.position : b.GetPos(rec);
        float worldYaw = b.GetYaw(rec);

        if (TryBuildAboardMount(hull, kind, worldPos, worldYaw, live, out var mount))
        {
            SetMount(kind, mount);
            ApplyMountToLiveAndRecord(b, hull, activeScene, mount, rec, retargetTrade: false);
            Mod.PurgeAirshipFromSceneSdf();
        }
    }

    internal static R4TraderMountState? SnapshotMounts(AirshipAsset? hull, string activeScene)
    {
        if (!IsActive) return null;
        try
        {
            if (hull?.Root != null && !string.IsNullOrEmpty(activeScene) && Mod.TraderCabinReadyShip == hull)
                AdoptUnclaimedCabinItems(hull, activeScene);

            var b = bound!;
            if (boxMount?.Pose.SupportTraderKind == KindRadio)
            {
                ValidateMountForSave(b, hull, activeScene, ref radioMount);
                ValidateMountForSave(b, hull, activeScene, ref boxMount);
            }
            else
            {
                ValidateMountForSave(b, hull, activeScene, ref boxMount);
                ValidateMountForSave(b, hull, activeScene, ref radioMount);
            }

            if (radioMount == null && boxMount == null) return null;
            return new R4TraderMountState
            {
                Radio = radioMount?.Pose.Copy(),
                Box = boxMount?.Pose.Copy()
            };
        }
        catch (Exception ex)
        {
            Guard.Failed(ex);
            return null;
        }
    }

    static void ValidateMountForSave(Binding b, AirshipAsset? hull, string activeScene, ref LiveMount? mount)
    {
        if (mount == null) return;
        var rec = b.RecordOf(mount.Kind);
        if (rec == null || !b.GetTaken(rec) || b.GetCarrying(rec) || !mount.Pose.Valid)
        {
            mount = null;
            return;
        }
        if (hull?.Root != null)
        {
            RefreshMountFromSupportIfPresent(hull, mount);
            Mod.GetTraderPersistHullPose(hull, out var persistPos, out var persistRot);
            var worldPos = persistPos + persistRot * V(mount.Pose.Position);
            float worldYaw = NormalizeYaw(persistRot.eulerAngles.y + mount.Pose.Yaw);
            if (!string.IsNullOrEmpty(activeScene))
            {
                b.SetPlaced(rec, true);
                b.SetPlaceValues(rec, activeScene, worldPos, worldYaw);
            }
            else
            {
                b.SetWorldPoseValues(rec, worldPos, worldYaw);
            }
        }
    }

    internal static void RestoreMounts(AirshipAsset? hull, string activeScene, SavedShip state, string? previousShipRegion)
    {
        if (!IsActive || hull?.Root == null || string.IsNullOrEmpty(activeScene)) return;
        try
        {
            var b = bound!;
            b.LoadIfNewSession();

            radioMount = RestoreSingle(b, KindRadio, state.TraderMounts?.Radio, previousShipRegion);
            boxMount = RestoreSingle(b, KindBox, state.TraderMounts?.Box, previousShipRegion);
            if (radioMount?.Pose.SupportTraderKind == KindBox && boxMount?.Pose.SupportTraderKind == KindRadio)
                boxMount.Pose.SupportTraderKind = KindNone;

            // Legacy / pre-compat saves where the player already placed the radio or box inside the parked cabin.
            if (Mod.TraderCabinReadyShip == hull)
            {
                if (boxMount == null) TryAdoptExisting(b, hull, activeScene, KindBox);
                if (radioMount == null) TryAdoptExisting(b, hull, activeScene, KindRadio);
            }

            nextAuditAt = 0f;
            if (radioMount != null || boxMount != null)
            {
                applyRetryBudget = 6;
                b.WorldApply();
            }
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    static LiveMount? RestoreSingle(Binding b, int kind, R4TraderMountPose? saved, string? previousShipRegion)
    {
        if (saved == null || !saved.Valid) return null;
        var rec = b.RecordOf(kind);
        if (rec == null || !b.GetTaken(rec) || b.GetCarrying(rec)) return null;
        return new LiveMount(kind, saved.Copy())
        {
            PendingDepartureScene = previousShipRegion
        };
    }

    internal static void Tick(AirshipAsset? hull, string activeScene)
    {
        if (!IsActive || hull?.Root == null || string.IsNullOrEmpty(activeScene)) return;
        float now = Time.unscaledTime;
        if (now < nextAuditAt) return;
        nextAuditAt = now + 0.8f;

        try
        {
            var b = bound!;
            if ((radioMount == null || boxMount == null) && Mod.TraderCabinReadyShip == hull)
                AdoptUnclaimedCabinItems(hull, activeScene);
            if (!HasAnyMounted) return;

            if (boxMount?.Pose.SupportTraderKind == KindRadio)
            {
                AuditSupportIntegrity(b, hull, activeScene, radioMount);
                AuditSupportIntegrity(b, hull, activeScene, boxMount);
            }
            else
            {
                AuditSupportIntegrity(b, hull, activeScene, boxMount);
                AuditSupportIntegrity(b, hull, activeScene, radioMount);
            }

            // TraderMoving.RadioClone.Tick() waits for PlayerControlMode.Normal before launching its
            // background template harvest coroutine. If the player stayed seated in the pilot's seat
            // (PlayerControlMode.Locked) across a region boundary, temporarily unlock for the single
            // RadioClone.Tick() check so the onboard radio still spawns normally.
            bool wasCloneBusy = b.IsRadioCloneBusy();
            if (radioMount != null && wasCloneBusy && !b.IsHarvesting() &&
                b.RadioCloneTick != null && Mod.IsPilotSeatControlLocked())
            {
                Mod.RunWithTemporaryNormalControlMode(b.RadioCloneTick);
            }

            bool harvesting = b.IsHarvesting();
            bool cloneBusy = wasCloneBusy || harvesting || b.IsRadioCloneBusy();
            var settings = b.GetSettings();
            bool radioEnabled = settings == null || b.GetEnableRadio(settings);
            bool boxEnabled = settings == null || b.GetEnableBox(settings);
            bool needApply = false;
            if (radioMount != null && !harvesting && radioEnabled)
            {
                var rec = b.RecordOf(KindRadio);
                if (rec != null && b.GetTaken(rec) && !b.GetCarrying(rec))
                {
                    var live = ResolveLiveObject(b, KindRadio, rec);
                    radioMount.Root = live;
                    if (live == null && !cloneBusy && applyRetryBudget > 0)
                    {
                        needApply = true;
                    }
                    else if (!b.GetAsReal(rec) && !b.GetRadioIsClone())
                    {
                        string orig = b.GetOriginObjScene(rec) ?? "";
                        bool templateReady = !string.IsNullOrEmpty(orig) && b.HasRadioTemplate(orig);
                        bool templateBecameReady = templateReady && !lastRadioTemplateReady;
                        lastRadioTemplateReady = templateReady;
                        if (templateReady && !cloneBusy && (applyRetryBudget > 0 || templateBecameReady))
                            needApply = true;
                    }
                    else
                    {
                        lastRadioTemplateReady = false;
                    }
                }
            }
            if (boxMount != null && !harvesting && boxEnabled)
            {
                var rec = b.RecordOf(KindBox);
                if (rec != null && b.GetTaken(rec) && !b.GetCarrying(rec))
                {
                    var live = ResolveLiveObject(b, KindBox, rec);
                    boxMount.Root = live;
                    if (live == null && applyRetryBudget > 0)
                        needApply = true;
                }
            }
            if (needApply)
            {
                if (applyRetryBudget > 0) applyRetryBudget--;
                b.WorldApply();
            }
        }
        catch (Exception ex) { Guard.Failed(ex); }
    }

    internal static int OwnsAboardTransformKind(Transform? tr)
    {
        if (tr == null || !HasAnyMounted) return KindNone;
        var r = radioMount?.Root;
        if (r != null && (tr == r.transform || tr.IsChildOf(r.transform))) return KindRadio;
        var bx = boxMount?.Root;
        if (bx != null && (tr == bx.transform || tr.IsChildOf(bx.transform))) return KindBox;
        return KindNone;
    }

    internal static int OwnsAboardColliderKind(Collider? c) => c != null ? OwnsAboardTransformKind(c.transform) : KindNone;
    internal static bool OwnsAboardTransform(Transform? tr) => OwnsAboardTransformKind(tr) != KindNone;
    internal static bool OwnsAboardCollider(Collider? c) => OwnsAboardColliderKind(c) != KindNone;

    internal static void SuspendAboardRenderers(Action<GameObject?> suspend)
    {
        if (!HasAnyMounted) return;
        if (radioMount?.Root != null) suspend(radioMount.Root);
        if (boxMount?.Root != null) suspend(boxMount.Root);
    }

    internal static bool IsPreviewObject(GameObject? go)
    {
        if (!assemblyPresent || go == null) return false;
        if (go.name == "TraderMoving_Preview") return true;
        if (!IsActive) return false;
        try
        {
            var prev = bound!.GetPreviewObj();
            return prev != null && (go == prev || go.transform.IsChildOf(prev.transform));
        }
        catch { return false; }
    }

    internal static bool IsPreviewCollider(Collider? c)
        => assemblyPresent && c != null && IsPreviewObject(c.gameObject);

    internal static bool IsExternallyManagedObject(GameObject? root)
    {
        if (!assemblyPresent || root == null) return false;
        string n = root.name;
        if (n is "TraderMoving_Radio" or "TraderMoving_Box" or "TraderMoving_Preview" or "TraderMoving_DummyRadio")
            return true;
        if (!IsActive) return false;
        if (radioMount?.Root != null && (root == radioMount.Root || root.transform.IsChildOf(radioMount.Root.transform)))
            return true;
        if (boxMount?.Root != null && (root == boxMount.Root || root.transform.IsChildOf(boxMount.Root.transform)))
            return true;
        try
        {
            var b = bound!;
            var bObj = b.GetBoxObj();
            if (bObj != null && (root == bObj || root.transform.IsChildOf(bObj.transform) || bObj.transform.IsChildOf(root.transform)))
                return true;
            // Guard FindVanillaRadio (which calls Resources.FindObjectsOfTypeAll<TraderRadio>) behind an O(1)
            // local component check so ordinary cabin gear/decorations never trigger a global scan.
            if (root.GetComponentInChildren<TraderRadio>(true) != null)
            {
                var rRec = b.RecordOf(KindRadio);
                if (rRec != null && b.GetTaken(rRec))
                {
                    var vanillaRadio = b.FindVanillaRadio(rRec);
                    if (vanillaRadio != null && (root == vanillaRadio || root.transform.IsChildOf(vanillaRadio.transform) || vanillaRadio.transform.IsChildOf(root.transform)))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    internal static bool IsPlacing()
    {
        if (!IsActive) return false;
        try { return bound!.GetPlacementBusy(); }
        catch { return false; }
    }

    internal static bool IsCarryingOrPlacing()
    {
        if (!IsActive) return false;
        try
        {
            var b = bound!;
            return b.GetCarryKind() != KindNone || b.GetPlacementBusy();
        }
        catch { return false; }
    }

    internal static bool ShouldYieldSafehouseKey()
    {
        if (!IsActive) return false;
        try
        {
            var b = bound!;
            if (b.GetCarryKind() != KindNone || b.GetPlacementBusy() || b.GetRemoteTradeActive())
                return true;
            if (b.GetArmedObj() != null)
                return true;

            var settings = b.GetSettings();
            if (settings == null) return false;
            var key = b.GetCarryKey(settings);
            if (key == KeyCode.None || !Input.GetKeyDown(key)) return false;

            int targetType = b.GetCrosshairTargetType();
            // TargetType: 1=VanillaRadio, 2=PortableRadio, 3=VanillaBox, 4=MovedBox
            if (targetType is 1 or 2) return b.GetEnableRadio(settings);
            if (targetType is 3 or 4) return b.GetEnableBox(settings);
            return false;
        }
        catch { return false; }
    }

    internal static bool BlocksRegionCrossing(out string reason) => BlocksTravelOrSummon(summoning: false, out reason);
    internal static bool BlocksSignalSummon(out string reason) => BlocksTravelOrSummon(summoning: true, out reason);

    static bool BlocksTravelOrSummon(bool summoning, out string reason)
    {
        reason = "";
        try
        {
            if (TraderRadio.s_IsOnRadio)
            {
                reason = summoning
                    ? L10n.Pick("请先结束无线电通话，再点燃信号棒召唤飞艇。", "Finish your radio call before lighting the signal flare.")
                    : L10n.Pick("即将跨区航行，请先结束无线电通话。", "Approaching region crossing — finish your radio call first.");
                return true;
            }
            if (IsActive)
            {
                var b = bound!;
                if (b.GetPlacementBusy() || (summoning && b.GetCarryKind() != KindNone))
                {
                    reason = summoning
                        ? L10n.Pick("请先把怀里的设备放稳，再点燃信号棒召唤飞艇。", "Set down what you're carrying before lighting the signal flare.")
                        : L10n.Pick("即将跨区航行，请先完成或取消手头设备的摆放。", "Approaching region crossing — finish or cancel placing the device first.");
                    return true;
                }
                if (b.GetRemoteTradeActive())
                {
                    reason = summoning
                        ? L10n.Pick("请先关闭商人交易界面，再点燃信号棒召唤飞艇。", "Close the trader menu before lighting the signal flare.")
                        : L10n.Pick("即将跨区航行，请先关闭商人交易界面。", "Approaching region crossing — close the trader menu first.");
                    return true;
                }
                var boxGo = b.GetBoxObj();
                if (boxGo != null)
                {
                    var eb = boxGo.GetComponentInChildren<ExchangeBox>(true);
                    if (eb != null && (eb.m_IsOpening || eb.m_ShowingPanel))
                    {
                        reason = summoning
                            ? L10n.Pick("请先关闭交易箱，再点燃信号棒召唤飞艇。", "Close the exchange box before lighting the signal flare.")
                            : L10n.Pick("即将跨区航行，请先关闭交易箱。", "Approaching region crossing — close the exchange box first.");
                        return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }
}

public sealed partial class Mod
{
#if TTAIRSHIP_POLICY_ONLY
    internal static AirshipAsset? TraderMountedShip => ship?.Root != null && ship.Root.activeInHierarchy ? ship : null;
    internal static AirshipAsset? TraderCabinReadyShip => TraderMountedShip != null && signalDescent == null ? ship : null;
    internal static string TraderActiveRegion => GameManager.m_ActiveScene ?? "";
    internal static string? TestRemoteTraderRegion;
    internal static R4TraderMountState? TestRemoteTraderMounts;
    internal static bool TestChartFocusedFlag;
    internal static int TestChartExitFrame = -1;
    internal static bool TestBoilerBusyFlag;
    internal static (Vector3 Pos, Quaternion Rot)? TestSignalLandingPose;
    internal static bool TryGetRemoteShipTraderMounts(string activeScene, out string remoteRegion, out R4TraderMountState remoteState)
    {
        if (!string.IsNullOrEmpty(TestRemoteTraderRegion) && TestRemoteTraderRegion != activeScene &&
            TestRemoteTraderMounts is { HasAny: true } tm)
        {
            remoteRegion = TestRemoteTraderRegion;
            remoteState = tm;
            return true;
        }
        remoteRegion = "";
        remoteState = null!;
        return false;
    }
    internal static bool IsBusyWithAirshipInteraction
        => OnLadder || controls.Seated || TestChartFocusedFlag || Time.frameCount == TestChartExitFrame || TestBoilerBusyFlag ||
           R4CargoSafehouse.EditingCabin || Time.frameCount == R4CargoSafehouse.LastStopFrame;
    internal static bool IsPilotSeatControlLocked()
        => controls.Seated && GameManager.Player.GetControlMode() == PlayerControlMode.Locked;
    internal static void RunWithTemporaryNormalControlMode(Action action)
    {
        if (!IsPilotSeatControlLocked()) { action(); return; }
        try
        {
            GameManager.Player.SimulatedControlMode = PlayerControlMode.Normal;
            action();
        }
        finally
        {
            if (controls.Seated) GameManager.Player.SimulatedControlMode = PlayerControlMode.Locked;
        }
    }
    internal static void GetTraderPersistHullPose(AirshipAsset hull, out Vector3 pos, out Quaternion rot)
    {
        if (signalDescent != null && TestSignalLandingPose is { } lp)
        {
            pos = lp.Pos;
            rot = lp.Rot;
            return;
        }
        pos = hull.Root.transform.position;
        rot = hull.Root.transform.rotation;
    }
#else
    internal static bool probingSignalLanding;
    internal static AirshipAsset? TraderMountedShip
        => ready && !faulted && !vaultReadOnlyMode && !probingSignalLanding &&
           ship?.Root != null && ship.Root.activeInHierarchy && scene == GameManager.m_ActiveScene
            ? ship : null;
    internal static AirshipAsset? TraderCabinReadyShip
        => TraderMountedShip != null && signalDescent == null ? ship : null;
    internal static string TraderActiveRegion => scene;
    internal static bool TryGetRemoteShipTraderMounts(string activeScene, out string remoteRegion, out R4TraderMountState remoteState)
    {
        if (loaded && voyage.Passage == null && !string.IsNullOrEmpty(voyage.Region) &&
            !string.Equals(voyage.Region, activeScene, StringComparison.Ordinal) &&
            voyage.Vessel?.TraderMounts is { HasAny: true } tm)
        {
            remoteRegion = voyage.Region;
            remoteState = tm;
            return true;
        }
        remoteRegion = "";
        remoteState = null!;
        return false;
    }
    internal static bool IsBusyWithAirshipInteraction
        => LiveHull() && (OnLadder || controls.Seated || chartFocused || Time.frameCount == chartExitFrame || boiler?.Busy == true ||
           R4CargoSafehouse.EditingCabin || Time.frameCount == R4CargoSafehouse.LastStopFrame);
    internal static bool IsPilotSeatControlLocked()
        => controls.Seated && seatOwner != null && seatOwner.GetControlMode() == PlayerControlMode.Locked;
    internal static void RunWithTemporaryNormalControlMode(Action action)
    {
        if (!IsPilotSeatControlLocked()) { action(); return; }
        var owner = seatOwner!;
        try
        {
            owner.SetControlMode(PlayerControlMode.Normal);
            action();
        }
        finally
        {
            if (controls.Seated && seatOwner == owner)
                owner.SetControlMode(PlayerControlMode.Locked);
        }
    }
    internal static void GetTraderPersistHullPose(AirshipAsset hull, out Vector3 pos, out Quaternion rot)
    {
        if (signalDescent is { } descent && descent.Hull == hull)
        {
            pos = descent.Landing;
            rot = descent.Facing;
            return;
        }
        pos = hull.Root.transform.position;
        rot = hull.Root.transform.rotation;
    }
#endif

    internal static Bounds? TryGetTraderObjectBounds(GameObject? root)
    {
        if (root == null) return null;
        var b = CargoBounds(root);
        if (b.size.sqrMagnitude > 1e-6f) return b;

        bool bounded = false;
        foreach (var bc in root.GetComponentsInChildren<BoxCollider>(true))
        {
            if (bc == null || bc.isTrigger) continue;
            var tr = bc.transform;
            var c = bc.center;
            var e = bc.size * .5f;
            for (int i = 0; i < 8; i++)
            {
                var pt = tr.TransformPoint(c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z));
                if (!bounded) { b = new Bounds(pt, Vector3.zero); bounded = true; }
                else b.Encapsulate(pt);
            }
        }
        return bounded ? b : new Bounds(root.transform.position + Vector3.up * .35f, new Vector3(.9f, .8f, .9f));
    }

    internal static void NotifyExternalSurfaceDetached(GameObject? prevRoot, Bounds? prevBounds)
    {
        if (deckItems.Count == 0) return;
        Transform? tr = prevRoot != null ? prevRoot.transform : null;
        Bounds? expanded = null;
        if (prevBounds is { } pb)
        {
            pb.Expand(new Vector3(.30f, .70f, .30f));
            expanded = pb;
        }

        bool any = false;
        foreach (var entry in deckItems)
        {
            var item = entry.Value;
            var s = item.Surface;
            bool matchSurface = s == null || (tr != null && (s.gameObject == prevRoot || s.transform.IsChildOf(tr)));
            bool matchAbove = !matchSurface && expanded is { } eb && item.Root != null && item.Root.activeInHierarchy &&
                              !IsWallOnlyCargo(item.Root) && !item.Pose.WallMounted &&
                              eb.Contains(item.Root.transform.position);
            if (matchSurface || matchAbove)
            {
                checkStandingItems.Add(entry.Key);
                any = true;
            }
        }
        if (any) UpdateChangedSupports();
    }

    internal static bool IsActiveDeckSupport(int supportId, GameObject supportRoot)
        => supportId != 0 && supportRoot != null && deckItems.TryGetValue(supportId, out var item) && item.Root == supportRoot && supportRoot.activeInHierarchy;

    internal static bool IsDeckItemHeld(int supportId)
        => supportId != 0 && deckItems.TryGetValue(supportId, out var item) && (item.Held || (item.Root != null && CargoInPlayerUse(item.Root)));

    internal static bool HasPendingCargoKey(R4CargoKey key)
        => key != null && missingCargo.Any(m => m.Key.Kind == key.Kind && m.Key.Id == key.Id && (key.Id.Length != 0 || m.Key.Name == key.Name));

    internal static bool TryResolveDeckSupportByKey(R4CargoKey key, out GameObject? root, out int supportId)
    {
        root = null;
        supportId = 0;
        if (key == null) return false;
        foreach (var entry in deckItems)
        {
            var item = entry.Value;
            if (item.Root == null || !item.Root.activeInHierarchy) continue;
            if (item.Pose.Key.Kind == key.Kind && item.Pose.Key.Id == key.Id &&
                (key.Id.Length != 0 || item.Pose.Key.Name == key.Name))
            {
                root = item.Root;
                supportId = entry.Key;
                return true;
            }
        }
        return false;
    }

    static CargoContact? ProbePointContact(Transform? ignoreItem, Vector3 origin, Vector3 direction, float distance)
    {
        CargoContact? nearest = null;
        foreach (var hit in Physics.RaycastAll(new Ray(origin, direction), distance, ~0, QueryTriggerInteraction.Ignore))
        {
            if (nearest.HasValue && hit.distance >= nearest.Value.Distance) continue;
            var c = hit.collider;
            if (c == null || !c.enabled || c.isTrigger || !c.gameObject.activeInHierarchy || IsPlayer(c) || IsPlacementCollider(c))
                continue;
            if (ignoreItem != null && (c.transform == ignoreItem || c.transform.IsChildOf(ignoreItem)))
                continue;
            CargoContact? contact = null;
            if (ship!.Owns(c) || R4TraderMoving.OwnsAboardCollider(c))
            {
                contact = new(c, null, true, hit.distance);
            }
            else
            {
                var owner = DeckOwner(c.transform);
                if (owner != null)
                {
                    if ((ignoreItem == null || !UnavailableSupport(owner, ignoreItem.gameObject)) &&
                        R4CargoIdentity.TryDescribe(owner.Root, false, out _))
                        contact = new(c, owner, true, hit.distance);
                }
                else
                {
                    var r = R4CargoIdentity.Root(c.gameObject);
                    if (r == null || !CargoInPlayerUse(r))
                        contact = new(c, null, false, hit.distance);
                }
            }
            if (contact.HasValue) nearest = contact;
        }
        return nearest;
    }

    internal static bool TryProbeTraderFloorSupport(GameObject? liveGo, Vector3 worldPos,
        out bool aboardSupport, out GameObject? supportRoot, out R4CargoKey? supportKey, out int supportId, out int supportTraderKind)
    {
        aboardSupport = false;
        supportRoot = null;
        supportKey = null;
        supportId = 0;
        supportTraderKind = R4TraderMoving.KindNone;
        if (ship?.Root == null) return false;

        CargoContact? hit = null;
        if (liveGo != null && liveGo.activeInHierarchy)
        {
            var bounds = CargoBounds(liveGo);
            if (bounds.size.sqrMagnitude > 1e-6f)
                hit = FloorContact(liveGo, bounds, .24f);
            hit ??= ProbePointContact(liveGo.transform, worldPos + Vector3.up * .12f, Vector3.down, .36f);
        }
        else
        {
            hit = ProbePointContact(null, worldPos + Vector3.up * .12f, Vector3.down, .36f);
        }

        if (!hit.HasValue) return false;
        aboardSupport = hit.Value.Aboard;
        if (aboardSupport)
        {
            supportTraderKind = R4TraderMoving.OwnsAboardColliderKind(hit.Value.Surface);
            if (supportTraderKind == R4TraderMoving.KindNone && hit.Value.Parent is { Root: not null } parent)
            {
                supportRoot = parent.Root;
                supportKey = parent.Pose.Key;
                supportId = parent.Root.GetInstanceID();
            }
        }
        return true;
    }

    internal static bool TrySettleTraderItemToFloor(GameObject? liveGo, Vector3 currentWorld,
        out Vector3 landedWorld, out bool landedAboard, out GameObject? supportRoot, out R4CargoKey? supportKey, out int supportId, out int supportTraderKind)
    {
        landedWorld = currentWorld;
        landedAboard = false;
        supportRoot = null;
        supportKey = null;
        supportId = 0;
        supportTraderKind = R4TraderMoving.KindNone;
        if (ship?.Root == null) return false;

        float maxDrop = R4CabinShape.Envelope.size.y + 2f;
        CargoContact? hit = null;
        if (liveGo != null && liveGo.activeInHierarchy)
        {
            var bounds = CargoBounds(liveGo);
            if (bounds.size.sqrMagnitude > 1e-6f)
                hit = FloorContact(liveGo, bounds, maxDrop);
            hit ??= ProbePointContact(liveGo.transform, currentWorld + Vector3.up * .09f, Vector3.down, .09f + maxDrop);
        }
        else
        {
            hit = ProbePointContact(null, currentWorld + Vector3.up * .09f, Vector3.down, .09f + maxDrop);
        }

        if (hit.HasValue)
        {
            float drop = Math.Max(0f, hit.Value.Distance - .09f);
            landedWorld = currentWorld + Vector3.down * drop;
            landedAboard = hit.Value.Aboard;
            if (landedAboard)
            {
                supportTraderKind = R4TraderMoving.OwnsAboardColliderKind(hit.Value.Surface);
                if (supportTraderKind == R4TraderMoving.KindNone && hit.Value.Parent is { Root: not null } parent)
                {
                    supportRoot = parent.Root;
                    supportKey = parent.Pose.Key;
                    supportId = parent.Root.GetInstanceID();
                }
            }
            return true;
        }

        R4CabinShape.Prepare(ship.Data);
        if (R4CabinShape.ContainsCabinCargo(ship.Root.transform.InverseTransformPoint(currentWorld)))
        {
            landedAboard = true;
            return true;
        }
        return false;
    }

    static partial void CheckExternallyManagedCargo(GameObject root, ref bool managed)
    {
        if (R4TraderMoving.IsExternallyManagedObject(root)) managed = true;
    }

    static partial void CarryExternalMounts() => R4TraderMoving.CarryWithHull(ship);
    static partial void CarryExternalSettlingPreview(Vector3 oldShipPos, Quaternion oldShipRot, Vector3 nextShipPos, Quaternion nextShipRot)
        => R4TraderMoving.CarrySettlingPreview(oldShipPos, oldShipRot, nextShipPos, nextShipRot);
    static partial void NotifyExternalSupportChanged() => R4TraderMoving.NotifySupportChanged();
    static partial void RestoreExternalMounts(SavedShip state, string? previousShipRegion)
        => R4TraderMoving.RestoreMounts(ship, TraderActiveRegion, state, previousShipRegion);
    static partial void TickExternalMounts() => R4TraderMoving.Tick(TraderMountedShip, TraderActiveRegion);
    static partial void ResetExternalMounts() => R4TraderMoving.ResetRuntime();
    static partial void CheckExternalPlacementCollider(Collider c, ref bool isPreview)
    {
        if (R4TraderMoving.IsPreviewCollider(c)) isPreview = true;
    }
    static partial void CheckSafehouseKeyYield(ref bool yieldKey)
    {
        if (R4TraderMoving.ShouldYieldSafehouseKey()) yieldKey = true;
    }
    static partial void CheckExternalPlacementPreview(GameObject? go, ref bool isPreview)
    {
        if (R4TraderMoving.IsPreviewObject(go)) isPreview = true;
    }
    static partial void CheckExternalMountCollider(Collider c, ref bool owned)
    {
        if (R4TraderMoving.OwnsAboardCollider(c)) owned = true;
    }
}
