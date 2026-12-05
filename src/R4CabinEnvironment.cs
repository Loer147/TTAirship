using Il2Cpp;
using UnityEngine;

namespace TTAirship;

internal sealed partial class R4CabinEnvironment : IDisposable
{
    readonly Transform shipRoot;
    readonly IndoorSpaceTrigger space;
    // The native outdoor loop keeps its wind speed, gust and intensity even
    // with the door shut. Only the listener's shelter colouring changes.
    PlayerManager? registeredPlayer;
    GameAudioManager? occludedMixer;
    AudioOcclusionLevel ownedLevel;
    bool refreshWeather;

    internal R4CabinEnvironment(Transform root)
    {
        shipRoot = root;
        var cabin = new GameObject("TTAirship_Cabin");
        cabin.transform.SetParent(root, false);
        // The hull moves around the player too. Register by local body position
        // so teleports, boarding and piloting all work without trigger callbacks.
        space = cabin.AddComponent<IndoorSpaceTrigger>();
        space.m_TriggerID = "TT_R4_Cabin";
        space.m_UseOutdoorTemperature = false;
        space.m_TemperatureDeltaCelsius = 0;
        space.m_DontCountAsInterior = false;
        space.m_UseOutdoorLighting = true;
        // The cabin supplies weather shelter. Keep the player's existing
        // outdoor cabin-fever exposure and hibernation time accounting.
        space.m_IgnoreCabinFever = true;
        space.m_IgnoreHibernation = true;
        space.m_ValidSafehouse = true;
    }

    internal void Update(CharacterController? capsule, bool outsideLadder, bool doorOpen, Camera? ear,bool roomClosed=false)
    {
        UpdateRoom(capsule,outsideLadder);
        UpdateHeating();
        if(refreshWeather){
            // The native status panel and Freezing read cached air temperature and
            // Wind.m_WindChill. Refresh them at the door, with the new room already set.
            refreshWeather=false;
            var weather=GameManager.GetWeatherComponent();
            var wind=GameManager.GetWindComponent();
            if(weather!=null && wind!=null){
                wind.UpdateWindOcclusion();
                weather.CalculateCurrentTemperature();
                wind.UpdateWindChill();
            }
        }
        bool closedEar=registeredPlayer!=null && (!doorOpen || roomClosed) && ear!=null &&
            R4CabinShape.Contains(shipRoot.InverseTransformPoint(ear.transform.position));
        var mixer=closedEar?GameAudioManager.Instance:null;
        var level=roomClosed && !doorOpen?AudioOcclusionLevel.HeavyOcclusion:AudioOcclusionLevel.MediumOcclusion;
        if(occludedMixer!=null && OwnedCount(occludedMixer)<=0)occludedMixer=null;
        if(occludedMixer!=null && (occludedMixer!=mixer || ownedLevel!=level ||
            ownedLevel==AudioOcclusionLevel.MediumOcclusion && occludedMixer.m_InsideHeavyOcclusionTriggerCount>0))
            ReleaseOcclusion();
        if(mixer==null || level==AudioOcclusionLevel.MediumOcclusion && mixer.m_InsideHeavyOcclusionTriggerCount>0)return;
        if(occludedMixer==null){
            mixer.EnterOcclusionTrigger(level);
            occludedMixer=mixer;
            ownedLevel=level;
        }else if(mixer.m_CurrentAudioOcclusionLevel<level){
            if(level==AudioOcclusionLevel.HeavyOcclusion)mixer.SetHeavyOcclusion();
            else mixer.SetMediumOcclusion();
        }
    }

    void UpdateRoom(CharacterController? capsule, bool outsideLadder)
    {
        if (outsideLadder || capsule == null ||
            !R4CabinShape.Contains(shipRoot.InverseTransformPoint(capsule.transform.TransformPoint(capsule.center))))
        {
            Leave();
            return;
        }

        var player = GameManager.GetPlayerManagerComponent();
        if (player != registeredPlayer)
            Leave();
        if (player == null)
            return;

        var active = player.m_IndoorSpaceTrigger;
        if (active != null && active != space)
        {
            // Preserve a native or Seamless Interiors space if both volumes overlap.
            Leave();
            return;
        }
        if (active == null){
            player.EnterIndoorSpaceTrigger(space);
            refreshWeather=true;
        }
        registeredPlayer = player;
    }

    int OwnedCount(GameAudioManager mixer)=>ownedLevel==AudioOcclusionLevel.HeavyOcclusion
        ?mixer.m_InsideHeavyOcclusionTriggerCount:mixer.m_InsideMediumOcclusionTriggerCount;
    void ReleaseOcclusion()
    {
        if (occludedMixer != null && OwnedCount(occludedMixer)>0){
            occludedMixer.ExitOcclusionTrigger(ownedLevel);
            occludedMixer.UpdateAudioOcclusion();
            if(occludedMixer.m_InsideHeavyOcclusionTriggerCount>0 && occludedMixer.m_CurrentAudioOcclusionLevel!=AudioOcclusionLevel.HeavyOcclusion)
                occludedMixer.SetHeavyOcclusion();
            else if(occludedMixer.m_InsideHeavyOcclusionTriggerCount==0 && occludedMixer.m_CurrentAudioOcclusionLevel==AudioOcclusionLevel.HeavyOcclusion){
                if(occludedMixer.m_InsideMediumOcclusionTriggerCount>0)occludedMixer.SetMediumOcclusion();
                else if(occludedMixer.m_InsideMildOcclusionTriggerCount>0)occludedMixer.SetMildOcclusion();
            }
        }
        occludedMixer = null;
    }

    internal void Leave()
    {
        ReleaseOcclusion();
        if (registeredPlayer != null && space != null){
            LeaveCargoCustomization();
            registeredPlayer.ExitIndoorSpaceTrigger(space);
            refreshWeather=true;
        }
        registeredPlayer = null;
    }

    public void Dispose()
    {
        Leave();
        ReleaseHeating();
        if (space != null)
            UnityEngine.Object.Destroy(space.gameObject);
    }

    partial void UpdateHeating();
    partial void ReleaseHeating();
    partial void LeaveCargoCustomization();
}
