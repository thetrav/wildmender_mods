using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NoSocial;

/// <summary>
/// Removes the game's links to platforms outside the game:
///  - the social icons and "Join Discord" button on the title screen (UITitleScreen shows them in main mode)
///  - any other external-link button (UIExternalLink opens a web page after a confirmation)
///  - the "Join Discord" button in the quit dialog (UIUtils.ConfirmQuit)
///  - the Help buttons, which open the FAQ on the game's website (title screen and pause menu)
///  - Discord Rich Presence (DiscordBehavior: shows your activity in Discord and offers "Ask to join")
/// Bug reports and multiplayer servers are left alone: they are part of the game, not social links.
/// </summary>
[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log = null!;
    internal static ConfigEntry<bool> HideSocialButtons = null!;
    internal static ConfigEntry<bool> HideHelpButtons = null!;
    internal static ConfigEntry<bool> DisableDiscordPresence = null!;
    private Harmony _harmony = null!;

    private void Awake()
    {
        Log = Logger;
        HideSocialButtons = Config.Bind("NoSocial", "HideSocialButtons", true,
            "Hide the social media icons, Discord buttons and other external links, and the Discord button in the quit dialog.");
        HideHelpButtons = Config.Bind("NoSocial", "HideHelpButtons", true,
            "Hide the Help buttons (title screen and pause menu), which open the FAQ on the game's website in a browser.");
        DisableDiscordPresence = Config.Bind("NoSocial", "DisableDiscordPresence", true,
            "Don't connect to Discord (Rich Presence: your current activity and 'Ask to join' shown in Discord). Needs a restart.");

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        foreach (var type in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
        {
            if (!type.GetCustomAttributes(typeof(HarmonyPatch), false).Any()) continue;
            try { _harmony.CreateClassProcessor(type).Patch(); }
            catch (System.Exception e) { Log.LogError($"Patch {type.Name} failed: {e.GetBaseException().Message}"); }
        }
        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded");
    }

    private void OnDestroy() => _harmony?.UnpatchSelf();

    private static void Hide(Component c)
    {
        if (c != null) c.gameObject.SetActive(false);
    }

    private static void Hide(GameObject go)
    {
        if (go != null) go.SetActive(false);
    }

    [HarmonyPatch(typeof(UITitleScreen), nameof(UITitleScreen.Awake))]
    private static class TitleScreenAwake
    {
        private static void Postfix(UITitleScreen __instance)
        {
            if (HideHelpButtons.Value) Hide(__instance.helpButton);
            if (HideSocialButtons.Value) { Hide(__instance.socialIconContainer); Hide(__instance.discordButtonContainer); }
        }
    }

    /// <summary>Main mode (the title screen's main menu) switches the social icons and Discord button back on.</summary>
    [HarmonyPatch(typeof(UITitleScreen), nameof(UITitleScreen.MainModeWithoutFadeOut))]
    private static class TitleScreenMainMode
    {
        private static void Postfix(UITitleScreen __instance)
        {
            if (!HideSocialButtons.Value) return;
            Hide(__instance.socialIconContainer);
            Hide(__instance.discordButtonContainer);
        }
    }

    [HarmonyPatch(typeof(UISystemMenu), nameof(UISystemMenu.Awake))]
    private static class PauseMenuAwake
    {
        private static void Postfix(UISystemMenu __instance)
        {
            if (HideHelpButtons.Value) Hide(__instance.helpButton);
        }
    }

    /// <summary>Every other button that opens a web page.</summary>
    [HarmonyPatch(typeof(UIExternalLink), nameof(UIExternalLink.Awake))]
    private static class ExternalLinkAwake
    {
        private static void Postfix(UIExternalLink __instance)
        {
            if (!HideSocialButtons.Value) return;
            Log.LogInfo($"Hiding external link '{__instance.name}' ({__instance.url})");
            Hide(__instance);
        }
    }

    /// <summary>The quit dialog, without its "Join Discord" button and the line asking you to join.</summary>
    [HarmonyPatch(typeof(UIUtils), nameof(UIUtils.ConfirmQuit))]
    private static class QuitDialog
    {
        private static bool Prefix()
        {
            if (!HideSocialButtons.Value) return true;
            var text = (UIUtils.ThanksForPlaying ?? "").Split('\n')[0];
            UISimpleDialog.Instance.Activate(text,
                new SimpleDelegateButtonAction(() => UIUtils.Quit, PlayerInput.UISubmitActionName, delegate
                {
                    UISimpleDialog.Instance.Deactivate();
                    Application.Quit();
                }, showKeyboardMouseIcon: false),
                new SimpleDelegateButtonAction(() => UIUtils.Cancel, PlayerInput.UICancelActionName, delegate
                {
                    UISimpleDialog.Instance.Deactivate();
                }, showKeyboardMouseIcon: false));
            return false;
        }
    }

    /// <summary>Never start the Discord SDK; the component removes itself before connecting.</summary>
    [HarmonyPatch(typeof(DiscordBehavior), nameof(DiscordBehavior.Awake))]
    private static class NoDiscordPresence
    {
        private static bool Prefix(DiscordBehavior __instance)
        {
            if (!DisableDiscordPresence.Value) return true;
            __instance.enabled = false;
            Object.Destroy(__instance);
            Log.LogInfo("Discord Rich Presence disabled");
            return false;
        }
    }
}
