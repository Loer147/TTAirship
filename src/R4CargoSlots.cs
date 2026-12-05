using System.Runtime.CompilerServices;
using Il2Cpp;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    // Cache the fixed sockets of this deck registration. Read the occupant every move:
    // the game may replace a pot, inspect it, or pick it up between two flight frames.
    sealed class CargoSocket
    {
        internal readonly GearPlacePoint Point;
        internal GearItem? Gear;
        internal Vector3 Offset,LastPosition;
        internal Quaternion Rotation,LastRotation;
        internal CargoSocket(GearPlacePoint point)=>Point=point;
    }
    static readonly ConditionalWeakTable<DeckItem,CargoSocket[]> cargoSlots=new();

    static void CarrySlotContents(DeckItem item)
    {
        var slots=cargoSlots.GetValue(item,static i=>i.Root.GetComponentsInChildren<GearPlacePoint>(true)
            .Where(s=>s!=null && R4CargoPayload.OwnedComponent(i.Root,s)).Select(s=>new CargoSocket(s)).ToArray());
        if(slots.Length==0)return;
        var owner=item.Root.transform;
        foreach(var state in slots){
            var slot=state.Point;
            if(slot==null || !slot.gameObject.activeInHierarchy){state.Gear=null;continue;}
            var gear=slot.GetPlacedGear();
            if(gear==null || !gear.gameObject.activeInHierarchy || gear.m_InPlayerInventory || gear.m_InsideContainer ||
               gear.m_IsInSatchel || gear.transform.IsChildOf(owner) || CargoInPlayerUse(gear.gameObject)){
                state.Gear=null;continue;
            }
            var t=gear.transform;
            if(state.Gear!=gear || !state.LastPosition.Equals(t.position) || !state.LastRotation.Equals(t.rotation)){
                var inverse=Quaternion.Inverse(item.LastOrientation);
                var offset=inverse*(t.position-item.LastPosition);
                var destination=owner.position+owner.rotation*offset;
                // The native reference can still contain an item that was just taken off.
                float radius=slot.MIN_DIST_GEAR_PLACEMENT;
                if((destination-slot.transform.position).sqrMagnitude>radius*radius){state.Gear=null;continue;}
                state.Gear=gear;state.Offset=offset;state.Rotation=inverse*t.rotation;
            }
            var position=owner.position+owner.rotation*state.Offset;
            var rotation=owner.rotation*state.Rotation;
            t.SetPositionAndRotation(position,rotation);
            // Keep a stable local pose rather than integrating frame-by-frame rounding across a region.
            state.LastPosition=t.position;state.LastRotation=t.rotation;
        }
    }

    static IEnumerable<GearItem> NestedCargoGear(GameObject root)
    {
        var seen=new HashSet<int>();
        foreach(var slot in root.GetComponentsInChildren<GearPlacePoint>(true)){
            if(slot==null || !R4CargoPayload.OwnedComponent(root,slot))continue;
            var gear=slot.GetPlacedGear();
            if(gear==null || !seen.Add(gear.gameObject.GetInstanceID()))continue;
            yield return gear;
            if(gear.m_CookingPotItem?.m_GearItemBeingCooked is {} food && seen.Add(food.gameObject.GetInstanceID()))
                yield return food;
        }
        foreach(var pot in root.GetComponentsInChildren<CookingPotItem>(true))
            if(pot!=null && R4CargoPayload.OwnedComponent(root,pot) &&
               pot.m_GearItemBeingCooked is {} food && seen.Add(food.gameObject.GetInstanceID()))
                yield return food;
    }
}
