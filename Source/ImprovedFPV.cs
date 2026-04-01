using GearsAPI.Settings.Global;
using GearsAPI.Settings.World;
using GearsAPI.Settings;
using HarmonyLib;
using System.Reflection;
using System.Collections.Generic;
using UniLinq;
using System.Reflection.Emit;
using UnityEngine;
using System.IO;

namespace ImprovedFPV
{
    public class ImprovedFPV : IModApi
    {
        private static bool inited = false;
        public void InitMod(Mod _modInstance)
        {
            if (inited)
            {
                return;
            }
            
            inited = true;
            FovOverrides.modPath = _modInstance.Path;
            Log.Out(" Loading Patch: " + GetType());
            var harmony = new Harmony(GetType().ToString());
            harmony.PatchAll(Assembly.GetExecutingAssembly());
        }
    }

    [HarmonyPatch]
    public class Patches
    {
        [HarmonyPatch(typeof(vp_FPWeapon), nameof(vp_FPWeapon.Start))]
        [HarmonyPostfix]
        private static void Postfix_vp_FPWeapon_Start(vp_FPWeapon __instance, ref float ___RenderingFieldOfView)
        {
            ___RenderingFieldOfView = FovOverrides.CurrentFov;
            // Also push into CameraMatrixOverride so melee/tools get the FOV too
            if (__instance.CameraMatrixOverride != null)
            {
                __instance.CameraMatrixOverride.fov = FovOverrides.CurrentFov;
            }
        }

        [HarmonyPatch(typeof(ItemActionZoom), nameof(ItemActionZoom.OnHoldingUpdate))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler_ItemActionZoom_OnHoldingUpdate(IEnumerable<CodeInstruction> instructions)
        {
            var codes = instructions.ToList();

            var fld_original = AccessTools.Field(typeof(vp_FPWeapon), nameof(vp_FPWeapon.originalRenderingFieldOfView));
            var fld_cur = AccessTools.Field(typeof(vp_FPWeapon), nameof(vp_FPWeapon.RenderingFieldOfView));
            var prop_value = AccessTools.PropertyGetter(typeof(FovOverrides), nameof(FovOverrides.CurrentFov));
            var prop_aimValue = AccessTools.PropertyGetter(typeof(FovOverrides), nameof(FovOverrides.CurrentAimFov));

            for (int i = 1; i < codes.Count; i++)
            {
                if (codes[i].StoresField(fld_cur))
                {
                    if (codes[i - 1].LoadsField(fld_original))
                    {
                        codes[i - 1] = new CodeInstruction(OpCodes.Call, prop_value);
                        codes.RemoveAt(i - 2);
                        i--;
                    }
                    else if (codes[i - 1].opcode == OpCodes.Conv_R4)
                    {
                        codes[i - 8] = new CodeInstruction(OpCodes.Call, prop_aimValue);
                        codes.Insert(i - 7, new CodeInstruction(OpCodes.Conv_R4));
                        codes.RemoveAt(i - 9);
                    }
                }
            }
            return codes;
        }

        [HarmonyPatch(typeof(vp_FPWeapon), nameof(vp_FPWeapon.UpdateZoom))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler_vp_FPWeapon_UpdateZoom(IEnumerable<CodeInstruction> instructions)
        {
            var codes = instructions.ToList();
            var mtd_smooth = AccessTools.Method(typeof(Mathf), nameof(Mathf.SmoothStep));

            for (int i = 0; i < codes.Count; i++)
            {
                if (codes[i].Calls(mtd_smooth))
                {
                    codes[i - 2].operand = 5f;
                    break;
                }
            }
            return codes;
        }

        [HarmonyPatch(typeof(EntityPlayerLocal), nameof(EntityPlayerLocal.SetFirstPersonView))]
        [HarmonyPostfix]
        private static void Postfix_EntityPlayerLocal_SetFirstPersonView(EntityPlayerLocal __instance)
        {
            if (__instance.vp_FPWeapon)
            {
                __instance.vp_FPWeapon.CacheRenderers();
            }
        }

        [HarmonyPatch(typeof(EntityPlayerLocal), nameof(EntityPlayerLocal.Awake))]
        [HarmonyPrefix]
        private static void Prefix_EntityPlayerLocal_Awake(EntityPlayerLocal __instance)
        {
            FovOverrides.LoadWeaponFovOverrides();
        }

        [HarmonyPatch(typeof(EntityPlayerLocal), nameof(EntityPlayerLocal.OnHoldingItemChanged))]
        [HarmonyPostfix]
        private static void Postfix_EntityPlayerLocal_OnHoldingItemChanged(EntityPlayerLocal __instance)
        {
            FovOverrides.UpdatePlayerFov(__instance);
        }

        [HarmonyPatch(typeof(SDCSUtils), nameof(SDCSUtils.CreateVizFP))]
        [HarmonyPostfix]
        private static void Postfix_SDCSUtils_CreateVizFP(EntityAlive entity)
        {
            (entity as EntityPlayerLocal)?.vp_FPWeapon?.CacheRenderers();
        }

        private static (List<ScreenSpaceParticleAspectScaler> tempScalers, float scale) scalerPair = new(new List<ScreenSpaceParticleAspectScaler>(), 1);
        [HarmonyPatch(typeof(CameraMatrixOverride), nameof(CameraMatrixOverride.UpdateRendererList))]
        [HarmonyPostfix]
        private static void Postfix_CameraMatrixOverride_UpdateRendererList(CameraMatrixOverride __instance)
        {
            scalerPair.tempScalers.Clear();
            __instance.GetComponentsInChildren<ScreenSpaceParticleAspectScaler>(true, scalerPair.tempScalers);
            scalerPair.scale = Mathf.Tan(__instance.fov * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(45f * 0.5f * Mathf.Deg2Rad);
        }

        [HarmonyPatch(typeof(ScreenSpaceParticleAspectScaler), nameof(ScreenSpaceParticleAspectScaler.Update))]
        [HarmonyPostfix]
        private static void Postfix_ScreenSpaceParticleAspectScaler_Update(ScreenSpaceParticleAspectScaler __instance)
        {
            if (scalerPair.tempScalers.Contains(__instance))
            {
                __instance.transform.localScale *= scalerPair.scale;
            }
        }
    }

    public class GearsImpl : IGearsModApi
    {
        public static bool gearsLoaded = false;

        public void InitMod(IGearsMod modInstance)
        {
            gearsLoaded = true;
        }

        public void OnGlobalSettingsLoaded(IModGlobalSettings modSettings)
        {
            ISliderGlobalSetting fovSettings = modSettings.GetTab("FovSettings").GetCategory("Main").GetSetting("FovValue") as ISliderGlobalSetting;
            ISliderGlobalSetting aimFovSettings = modSettings.GetTab("FovSettings").GetCategory("Main").GetSetting("AimFovValue") as ISliderGlobalSetting;
            if (int.TryParse(fovSettings.CurrentValue, out int cur))
            {
                FovOverrides.defaultFov = cur;
            }
            if (int.TryParse(aimFovSettings.CurrentValue, out int aimCur))
            {
                FovOverrides.defaultAimFov = aimCur;
            }
            fovSettings.OnSettingChanged += static (settings, value) =>
            {
                if (int.TryParse(value, out int curFov))
                {
                    FovOverrides.defaultFov = curFov;
                }
                FovOverrides.UpdatePlayerFov();
            };
            aimFovSettings.OnSettingChanged += static (settings, value) =>
            {
                if (int.TryParse(value, out int curAimFov))
                {
                    FovOverrides.defaultAimFov = curAimFov;
                }
                FovOverrides.UpdatePlayerFov();
            };

        }

        public void OnWorldSettingsLoaded(IModWorldSettings worldSettings)
        {

        }
    }

    public static class FovOverrides
    {
        public static float CurrentFov { get; set; } = 45f;
        public static int CurrentAimFov { get; set; } = 45;
        public static float defaultFov = 45f;
        public static int defaultAimFov = 45;
        public static string modPath = "";
        public static Dictionary<int, (float fov, int aimFov)> dict_id_fov = new Dictionary<int, (float, int)>();

        public static void LoadWeaponFovOverrides()
        {
            dict_id_fov.Clear();
            if (string.IsNullOrEmpty(modPath))
            {
                return;
            }
            string configPath = Path.Combine(modPath, "ItemRules.txt");
            if (File.Exists(configPath))
            {
                using (var reader = new StreamReader(configPath))
                {
                    while (!reader.EndOfStream)
                    {
                        string line = reader.ReadLine();
                        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                        {
                            continue;
                        }
                        if (line.Contains(","))
                        {
                            var parts = line.Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[0]) && float.TryParse(parts[1].Trim(), out float fov))
                            {
                                parts[0] = parts[0].Trim();
                                if (parts[0] == "*")
                                {
                                    if (!GearsImpl.gearsLoaded)
                                    {
                                        defaultFov = fov;
                                        if (parts.Length > 2 && int.TryParse(parts[2].Trim(), out int aimFov))
                                        {
                                            defaultAimFov = aimFov;
                                        }
                                        else
                                        {
                                            defaultAimFov = 45;
                                        }
                                    }
                                }
                                else
                                {
                                    ItemClass itemClass = ItemClass.GetItemClass(parts[0]);
                                    if (itemClass != null)
                                    {
                                        dict_id_fov[itemClass.Id] = (fov, (parts.Length > 2 && int.TryParse(parts[2].Trim(), out int aimFov) ? aimFov : (int)fov));
                                    }
                                    else
                                    {
                                        Log.Warning($"ImprovedFPV: Item class '{parts[0]}' not found in ItemRules.txt.");
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        public static void UpdatePlayerFov(EntityPlayerLocal player = null)
        {
            if (!player)
            {
                player = GameManager.Instance?.World?.GetPrimaryPlayer();
                if (!player)
                {
                    return;
                }
            }
            if (dict_id_fov.TryGetValue(player.inventory.holdingItem.Id, out var pair))
            {
                CurrentFov = pair.fov;
                CurrentAimFov = pair.aimFov;
            }
            else
            {
                CurrentFov = defaultFov;
                CurrentAimFov = defaultAimFov;
            }
            if (player.vp_FPWeapon)
            {
                player.vp_FPWeapon.RenderingFieldOfView = CurrentFov;
                // Push into CameraMatrixOverride — this is what makes melee/tools actually respond
                if (player.vp_FPWeapon.CameraMatrixOverride != null)
                {
                    player.vp_FPWeapon.CameraMatrixOverride.fov = CurrentFov;
                }
            }
        }
    }

    public class ConsoleCmdRefreshFovOverrides : ConsoleCmdAbstract
    {
        public override int DefaultPermissionLevel => 1000;
        public override bool IsExecuteOnClient => true;

        public override void Execute(List<string> _params, CommandSenderInfo _senderInfo)
        {
            FovOverrides.LoadWeaponFovOverrides();
            FovOverrides.UpdatePlayerFov();
            Log.Out("ImprovedFPV: ItemRules overrides have been refreshed.");
        }

        public override string[] getCommands()
        {
            return new[] { "fpvrefresh" };
        }

        public override string getDescription()
        {
            return "Refreshes ImprovedFPV item FOV rules from ItemRules.txt.";
        }
    }
}