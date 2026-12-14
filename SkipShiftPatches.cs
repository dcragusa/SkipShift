using System;
using System.Globalization;
using BBI.Unity.Game;
using Carbon.Audio;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace SkipShift
{
    [HarmonyPatch]
    internal static class SkipShiftPatches
    {
        private static readonly WwiseShortID sEventTagKey = WwiseShortID.HashString("event");
        private static readonly WwiseShortID sHabGreetingTagValue = WwiseShortID.HashString("hab_greeting");
        private static readonly AccessTools.FieldRef<ShiftCycleController, GameObject> sDeductionPrefabRef =
            SafeFieldRef<ShiftCycleController, GameObject>("m_DeductionsEntryPrefab");

        private static readonly AccessTools.FieldRef<ShiftCycleController, Transform> sDeductionsListRef =
            SafeFieldRef<ShiftCycleController, Transform>("m_DeductionsList");

        private static readonly AccessTools.FieldRef<ShiftCycleController, TextMeshProUGUI> sTotalDeductionsTextRef =
            SafeFieldRef<ShiftCycleController, TextMeshProUGUI>("m_TotalDeductionsText");

        private static readonly AccessTools.FieldRef<ShiftCycleController, TextMeshProUGUI> sNewDebtTextRef =
            SafeFieldRef<ShiftCycleController, TextMeshProUGUI>("m_NewDebtText");

        private static readonly AccessTools.FieldRef<PostMissionDeductionUIEntry, LocalizedTextMeshProUGUI> sEntryObjectNameRef =
            SafeFieldRef<PostMissionDeductionUIEntry, LocalizedTextMeshProUGUI>("m_ObjectName");

        private static AccessTools.FieldRef<T, TField> SafeFieldRef<T, TField>(string fieldName)
        {
            try { return AccessTools.FieldRefAccess<T, TField>(fieldName); }
            catch { return null; }
        }

        [HarmonyPatch(typeof(JobBoardScreenController), "ShowJobBoard")]
        [HarmonyPostfix]
        private static void JobBoardScreenController_ShowJobBoard_Postfix(JobBoardScreenController __instance)
        {
            SkipShiftManager.Instance?.ResetSkipBusyFlag();
            SkipShiftButtonController.AttachAndRefresh(__instance);
        }

        [HarmonyPatch(typeof(JobBoardScreenController), "DisplayBoardRefreshInfo")]
        [HarmonyPostfix]
        private static void JobBoardScreenController_DisplayBoardRefreshInfo_Postfix(JobBoardScreenController __instance)
        {
            SkipShiftButtonController.RefreshVisuals(__instance);
        }

        [HarmonyPatch(typeof(GameSession), "get_NumDeaths")]
        [HarmonyPrefix]
        private static bool GameSession_NumDeaths_Prefix(ref int __result)
        {
            var mgr = SkipShiftManager.Instance;
            if (mgr != null && mgr.SuppressDeathPenaltyDuringSkip)
            {
                __result = 0;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ShiftCycleController), "RefreshEntries")]
        [HarmonyPostfix]
        private static void ShiftCycleController_RefreshEntries_Postfix(ShiftCycleController __instance)
        {
            var mgr = SkipShiftManager.Instance;
            if (mgr == null || !mgr.IsPendingSkipShiftInvoice) return;

            mgr.IsPendingSkipShiftInvoice = false;
            mgr.SuppressDeathPenaltyDuringSkip = false;

            try
            {
                double penalty = Plugin.ConfigSettings != null ? Plugin.ConfigSettings.SickDayPenaltyAmount.Value : 100000.0;
                string heading = Plugin.SickDayHeading;

                var profile = PlayerProfileService.Instance != null ? PlayerProfileService.Instance.Profile : null;
                if (__instance != null && profile != null && penalty > 0.0)
                {
                    GameObject prefab = sDeductionPrefabRef != null ? sDeductionPrefabRef(__instance) : null;
                    Transform listParent = sDeductionsListRef != null ? sDeductionsListRef(__instance) : null;

                    if (prefab != null && listParent != null)
                    {
                        var rowGo = UnityEngine.Object.Instantiate(prefab, listParent);
                        var entry = rowGo != null ? rowGo.GetComponent<PostMissionDeductionUIEntry>() : null;
                        if (entry != null)
                        {
                            entry.Initialize(string.Empty, penalty.ToString("N"), string.Empty);
                            if (sEntryObjectNameRef != null)
                            {
                                var locText = sEntryObjectNameRef(entry);
                                if (locText != null)
                                {
                                    locText.ChangeFieldByStringContent(heading);
                                }
                            }
                        }
                    }

                    CurrencyInstance debtCurrency = null;
                    if (profile.DifficultyMode != null &&
                        profile.DifficultyMode.DebtInterestAsset != null &&
                        profile.DifficultyMode.DebtInterestAsset.Data.Currency != null &&
                        profile.CurrencyController != null)
                    {
                        debtCurrency = profile.CurrencyController.GetCurrency(
                            profile.DifficultyMode.DebtInterestAsset.Data.Currency.ID);
                    }

                    if (debtCurrency != null && Main.EventSystem != null)
                    {
                        Main.EventSystem.Post(CurrencyChangedEvent.Subtract(debtCurrency.CurrencyAssetID, (float)penalty));
                    }

                    TextMeshProUGUI totalText = sTotalDeductionsTextRef != null ? sTotalDeductionsTextRef(__instance) : null;
                    if (totalText != null)
                    {
                        double baseDeductions = 0.0;
                        double.TryParse(totalText.text, NumberStyles.Number, CultureInfo.CurrentCulture, out baseDeductions);
                        totalText.text = (baseDeductions + penalty).ToString("N");
                    }

                    TextMeshProUGUI newDebtText = sNewDebtTextRef != null ? sNewDebtTextRef(__instance) : null;
                    if (newDebtText != null && debtCurrency != null && profile.DifficultyMode != null)
                    {
                        double newDebt = profile.DifficultyMode.StartingDebtAmount - (double)debtCurrency.Amount;
                        newDebtText.SetText(newDebt.ToString("N"), true);
                        Plugin.Log?.LogInfo($"Applied '{heading}' (${penalty:N0}). Updated debt: ${newDebt:N2}");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"Error injecting Unauthorized Sick Day Penalty: {ex}");
            }

            mgr.SaveProfileSafely();
        }

        [HarmonyPatch(typeof(LynxSpeechEventController), "RequestSpeech")]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)]
        private static bool LynxSpeechEventController_RequestSpeech_Prefix(
            AudioTagCollection query,
            LynxSpeechEventCallback.EventStartedCallback eventStartedCallback,
            LynxSpeechEventCallback.EventEndedCallback eventEndedCallback)
        {
            var mgr = SkipShiftManager.Instance;
            if (mgr == null || !mgr.IsPendingSickDayGreeting || query == null) return true;

            if (query.TryGetTagForKey(sEventTagKey, out AudioTag tag) && tag.Value == sHabGreetingTagValue)
            {
                mgr.IsPendingSickDayGreeting = false;
                mgr.PlayPendingSickDayGreeting(eventStartedCallback, eventEndedCallback);
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(ShiftCycleController), "OnHide")]
        [HarmonyPostfix]
        private static void ShiftCycleController_OnHide_Postfix()
        {
            var mgr = SkipShiftManager.Instance;
            if (mgr == null) return;
            mgr.IsPendingSkipShiftInvoice = false;
            mgr.SuppressDeathPenaltyDuringSkip = false;
        }
    }
}
