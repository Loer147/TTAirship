extern alias Il2Cpp;
using Il2Cpp;
using Il2CppInterop.Runtime;
using Il2CppTLD.IntBackedUnit;
using Il2CppTLD.Interactions;
using UnityEngine;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal static partial class R14Furnishing
{
    static void FitToilet(Transform mark,R14Interior.Item item)
    {
        // This child name is the water record's path in existing airship saves.
        var bowl=new GameObject("OBJ_BathroomToilet_LOD0");
        bowl.transform.SetParent(mark,false);
        bowl.layer=vp_Layer.InteractiveProp;
        R14Interior.FitParts(bowl.transform,item.Parts,true,collisionRoot:bowl);
        bowl.AddComponent<ObjectGuid>();
        var water=bowl.AddComponent<WaterSource>();
        water.m_MinStarting=ItemLiquidVolume.FromLiters(1.5f);
        water.m_MaxStarting=ItemLiquidVolume.FromLiters(2);
        water.m_Capacity=ItemLiquidVolume.FromLiters(3);
        water.m_SpawnChance=100;
        water.m_ChanceContaminated=0;
        water.m_OpenAudio="";
        water.m_TakeAudio="Play_WaterCollectionToilet";
        water.m_PickWater=new(){m_PanelReference=Il2CppTLD.UI.PanelReference.Get(Il2CppType.Of<Panel_PickWater>())};

        // Same serialized event as the original toilet. Unity remaps its target
        // to the cloned bowl, including instances loaded by the inventory system.
        var interaction=bowl.AddComponent<SimpleInteraction>();
        interaction.m_DefaultHoverText=new(){m_LocalizationID="GAMEPLAY_Toilet"};
        interaction.m_EnableInSafehouseEditMode=false;
        var action=new InteractionEvent();
        action.m_PersistentCalls.AddListener();
        action.m_PersistentCalls.RegisterVoidPersistentListener(0,water,Il2CppType.Of<WaterSource>(),nameof(WaterSource.PerformInteraction));
        action.SetPersistentListenerState(0,UnityEngine.Events.UnityEventCallState.RuntimeOnly);
        interaction.m_EventEntries=new Il2Cpp::Il2CppSystem.Collections.Generic.List<InteractionEventEntry>();
        interaction.m_EventEntries.Add(new(){m_EventType=InteractionEventType.PerformInteraction,m_Event=action});
    }

    static void FitVanity(GameObject root,Transform mark,R14Interior.Item item)
    {
        R14Interior.FitParts(mark,item.Parts,true,collisionRoot:root);
        var fronts=item.Compartments!;
        var donor=Prefab("bbfa150eb8001244e96ba86bf6ff8c5d").transform;
        // Keep the four inventory paths used in existing saves, in their original order.
        FitFront(0,"HingeRight","Hinge","OBJ_KitchenCabinetDoorB",false);
        FitFront(1,"HingeLeft","Hinge","OBJ_KitchenCabinetDoorC",false);
        FitFront(2,"OBJ_KitchenDrawerB_Pullout2","Hinge","OBJ_KitchenCabinetDoorD",true);
        FitFront(3,"OBJ_KitchenDrawerB_Pullout1","RepairedHinge1","OBJ_KitchenCabinetDoorB",true);

        void FitFront(int index,string source,string mountName,string containerName,bool drawer)
        {
            var part=fronts[index];
            var mount=drawer?new GameObject(mountName).transform:
                UObject.Instantiate(donor.Find(source),root.transform,false);
            mount.SetParent(root.transform,false);
            mount.name=mountName;
            mount.localPosition=AirshipAsset.V(part.Pivot);
            mount.localRotation=Quaternion.identity;
            mount.localScale=Vector3.one;
            var section=drawer?UObject.Instantiate(donor.Find(source),mount,false):mount.GetComponentInChildren<Container>(true).transform;
            section.name=containerName;
            section.localPosition=Vector3.zero;
            section.localRotation=Quaternion.identity;
            section.localScale=Vector3.one;
            foreach(var renderer in section.GetComponentsInChildren<Renderer>(true))renderer.enabled=false;
            foreach(var col in section.GetComponentsInChildren<Collider>(true))col.enabled=false;
            section.GetComponent<ObjectAnim>().m_Target=drawer?section.gameObject:mount.gameObject;
            section.GetComponent<ContainerInteraction>().m_Container=section.GetComponent<Container>();
            // Put the hit collider directly on the native action, leaving ceramic and carcass fixed.
            R14Interior.FitParts(section,part.Parts,true,collisionRoot:section.gameObject);
        }
    }
}
