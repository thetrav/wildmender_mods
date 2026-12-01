using System.Linq;
using HarmonyLib;
using Muse.Oasis.CharacterMotion;
using UnityEngine;

namespace FixCutscene;

/// <summary>
/// Temporary diagnostics for cutscenes rendering black under Proton.
/// Cutscenes are in-engine (BasicCutsceneCameraController moves the FollowCamera in Manual mode;
/// CameraFade draws a full-screen black UI Image), not video. While the local player is in a
/// cutscene this logs the camera and fade state once a second, and hotkeys toggle suspects live:
///   F9  : force the CameraFade overlay off
///   F10 : toggle post-processing behaviours (PostProcessLayer etc.) on the main camera
///   F11 : toggle the game's UpscalingCamera behaviour
/// </summary>
internal static class CutsceneDiagnostics
{
    private static float _nextLog;

    [HarmonyPatch(typeof(BasicCutsceneCameraController), nameof(BasicCutsceneCameraController.Trigger))]
    private static class LogShots
    {
        private static void Prefix(BasicCutsceneCameraController __instance)
        {
            if (!Plugin.Enabled.Value) return;
            foreach (var s in __instance.shots)
                Plugin.Log.LogInfo($"[cutscene] shot '{s.shotName}' len={s.adjustedShotLength:F1}s black={s.blackScreenTime:F1}s " +
                                   $"fadeFromBlack={s.fadeFromBlackTime:F1}s blackForever={s.setBlackIndefinitely} underground={s.forceCameraUnderground}");
        }
    }

    internal static void Update()
    {
        if (!Plugin.Enabled.Value) return;
        var player = OasisPlayer.Instance;
        bool inCutscene = player != null && player.Driver != null && player.Driver.NextOrCurrentState == typeof(CutsceneState);

        if (Input.GetKeyDown(KeyCode.F9) && CameraFade.Instance != null)
        {
            CameraFade.Instance.Stop();
            Plugin.Log.LogInfo("[cutscene] F9: forced CameraFade off");
        }
        if (Input.GetKeyDown(KeyCode.F10)) Toggle(b => b.GetType().Name.Contains("PostProcess"), "post-processing");
        if (Input.GetKeyDown(KeyCode.F11)) Toggle(b => b.GetType().Name == "UpscalingCamera", "UpscalingCamera");

        if (!inCutscene || Time.unscaledTime < _nextLog) return;
        _nextLog = Time.unscaledTime + 1f;
        Plugin.Log.LogInfo("[cutscene] " + Describe());
    }

    private static void Toggle(System.Func<Behaviour, bool> match, string what)
    {
        var cam = FollowCamera.Instance?.Camera ?? Camera.main;
        if (cam == null) return;
        var targets = cam.GetComponentsInParent<Behaviour>(true).Concat(cam.GetComponents<Behaviour>())
            .Where(b => b != null && match(b)).Distinct().ToList();
        foreach (var b in targets) b.enabled = !b.enabled;
        Plugin.Log.LogInfo($"[cutscene] toggled {what}: " +
                           (targets.Count == 0 ? "none found" : string.Join(", ", targets.Select(b => $"{b.GetType().Name}={b.enabled}"))));
    }

    private static string Describe()
    {
        var fc = FollowCamera.Instance;
        var cam = fc?.Camera ?? Camera.main;
        var fade = CameraFade.Instance;
        string camInfo = cam == null ? "no camera" :
            $"cam '{cam.name}' enabled={cam.enabled} active={cam.gameObject.activeInHierarchy} pos={cam.transform.position} " +
            $"rot={cam.transform.eulerAngles} fov={cam.fieldOfView:F0} clip={cam.nearClipPlane:F2}-{cam.farClipPlane:F0} " +
            $"mask=0x{cam.cullingMask:X} clear={cam.clearFlags} target={(cam.targetTexture != null ? cam.targetTexture.name : "screen")} " +
            $"comps=[{string.Join(", ", cam.GetComponents<Behaviour>().Where(b => b != null && b != cam).Select(b => $"{b.GetType().Name}:{(b.enabled ? 1 : 0)}"))}]";
        string followed = fc?.followed == null ? "null" : $"{fc.followed.name}@{fc.followed.position}";
        var cams = Camera.allCameras.Select(c => $"{c.name}(d{c.depth})");
        return $"fade={(fade == null ? "none" : $"{fade.CurrentFade:F2} img={fade.toFade?.enabled}")} mode={fc?.Mode} followed={followed} " +
               $"timeScale={Time.timeScale} cams=[{string.Join(", ", cams)}] {camInfo}";
    }
}
