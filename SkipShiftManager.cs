using System;
using System.Collections;
using System.Threading.Tasks;
using BBI.Unity.Game;
using Doozy.Engine.UI;
using HarmonyLib;
using UnityEngine;

namespace SkipShift
{
    public class SkipShiftManager : MonoBehaviour
    {
        public static SkipShiftManager Instance { get; private set; }

        public bool IsSkipping { get; private set; }
        public bool IsPendingSkipShiftInvoice { get; set; }
        public bool IsPendingSickDayGreeting { get; set; }
        public bool SuppressDeathPenaltyDuringSkip { get; set; }

        private UIView _activeJobBoardView;

        private static readonly AccessTools.FieldRef<JobBoardScreenController, GameObject> sTrainingContainerRef =
            SafeFieldRef<JobBoardScreenController, GameObject>("m_TrainingShipContentContainer");

        private static readonly AccessTools.FieldRef<JobBoardScreenController, GameObject> sIndustrialContainerRef =
            SafeFieldRef<JobBoardScreenController, GameObject>("m_IndustrialActionContentContainer");

        private static readonly AccessTools.FieldRef<ShiftCycleController, UIView> sShiftCycleViewRef =
            SafeFieldRef<ShiftCycleController, UIView>("m_UIView");

        private static readonly System.Reflection.MethodInfo sUnloadHabMethod =
            AccessTools.Method(typeof(SceneLoader), "UnloadHabAndResumeShiftAsync_Step1_UnloadHabScene");

        private static readonly System.Reflection.MethodInfo sRefreshEntriesMethod =
            AccessTools.Method(typeof(ShiftCycleController), "RefreshEntries");

        private static AccessTools.FieldRef<T, TField> SafeFieldRef<T, TField>(string fieldName)
        {
            try { return AccessTools.FieldRefAccess<T, TField>(fieldName); }
            catch { return null; }
        }

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            SickDayVoicePlayer.Stop();
            if (Instance == this) Instance = null;
        }

        public void ResetSkipBusyFlag()
        {
            IsSkipping = false;
            IsPendingSickDayGreeting = false;
        }

        public void PlayPendingSickDayGreeting(
            LynxSpeechEventCallback.EventStartedCallback startedCallback = null,
            LynxSpeechEventCallback.EventEndedCallback endedCallback = null)
        {
            SickDayVoicePlayer.PlayNext(this, startedCallback, endedCallback);
        }

        public bool CanSkipShift(JobBoardScreenController board, out string reason)
        {
            if (IsSkipping)
            {
                reason = "Skip shift already in progress.";
                return false;
            }

            var st = GameSession.CurrentSessionType;
            if (st == GameSession.SessionType.FreeMode ||
                st == GameSession.SessionType.Challenge ||
                st == GameSession.SessionType.WeeklyShip)
            {
                reason = $"Unavailable in {st} mode.";
                return false;
            }

            var pps = PlayerProfileService.Instance;
            if (pps == null || !pps.ValidProfileLoaded() || pps.Profile == null)
            {
                reason = "No active profile loaded.";
                return false;
            }

            if (!pps.Profile.TutorialCompleted)
            {
                reason = "Unavailable during tutorial.";
                return false;
            }

            if (board != null)
            {
                if (sTrainingContainerRef != null)
                {
                    var trainingGo = sTrainingContainerRef(board);
                    if (trainingGo != null && trainingGo.activeInHierarchy)
                    {
                        reason = "Unavailable on training ship.";
                        return false;
                    }
                }

                if (sIndustrialContainerRef != null)
                {
                    var indGo = sIndustrialContainerRef(board);
                    if (indGo != null && indGo.activeInHierarchy)
                    {
                        reason = "Unavailable during Industrial Action.";
                        return false;
                    }
                }
            }

            reason = string.Empty;
            return true;
        }

        public void TriggerSkipShift(JobBoardScreenController board)
        {
            if (!CanSkipShift(board, out string reason))
            {
                Plugin.Log?.LogWarning($"SkipShift blocked: {reason}");
                return;
            }

            var btnCtrl = board != null ? board.GetComponent<SkipShiftButtonController>() : null;
            _activeJobBoardView = btnCtrl != null ? btnCtrl.JobBoardView : (board != null ? board.GetComponentInParent<UIView>() : null);

            if (Plugin.ConfigSettings != null && Plugin.ConfigSettings.SimpleRefresh.Value)
            {
                StartCoroutine(RunSimpleRefreshCoroutine(board));
                return;
            }

            StartCoroutine(RunSkipShiftCoroutine(board));
        }

        private IEnumerator RunSimpleRefreshCoroutine(JobBoardScreenController board)
        {
            IsSkipping = true;
            SkipShiftButtonController.RefreshVisuals(board);

            var profile = PlayerProfileService.Instance?.Profile;
            if (profile == null)
            {
                IsSkipping = false;
                SkipShiftButtonController.RefreshVisuals(board);
                yield break;
            }

            // Force a full Job Board regeneration without ending the shift or charging any fees
            profile.RemainingShiftsTillBoardRefresh = 0;

            try
            {
                using (var addressableCache = new AddressableCache())
                {
                    var handle = JobBoardUtils.RefreshJobBoardShipsAsync(addressableCache);
                    if (handle != null)
                    {
                        float elapsed = 0f;
                        while (!handle.IsDone && elapsed < 20f)
                        {
                            elapsed += Time.unscaledDeltaTime;
                            yield return null;
                        }

                        if (!handle.IsDone)
                        {
                            Plugin.Log?.LogWarning("SimpleRefresh timed out waiting for JobBoardUtils.RefreshJobBoardShipsAsync.");
                        }
                        else
                        {
                            Plugin.Log?.LogInfo(
                                $"SimpleRefresh finished: Status={handle.Status}, RemainingShiftsTillBoardRefresh={profile.RemainingShiftsTillBoardRefresh}");
                        }
                    }
                }
            }
            finally
            {
                SaveProfileSafely();
                IsSkipping = false;
            }

            if (board != null)
            {
                board.ShowJobBoard();
            }
            else
            {
                SkipShiftButtonController.RefreshVisuals(board);
            }
        }

        private IEnumerator RunSkipShiftCoroutine(JobBoardScreenController board)
        {
            IsSkipping = true;

            var profile = PlayerProfileService.Instance?.Profile;
            if (profile == null)
            {
                IsSkipping = false;
                yield break;
            }

            // 1. Mark $0 earnings, enable pending shift expenses, and tick down board refresh counter
            profile.PreviousShiftEarnings = 0f;
            profile.HasPendingShiftExpenses = true;
            profile.RemainingShiftsTillBoardRefresh = Mathf.Max(0, profile.RemainingShiftsTillBoardRefresh - 1);

            IsPendingSkipShiftInvoice = true;
            IsPendingSickDayGreeting = Plugin.ConfigSettings == null || Plugin.ConfigSettings.EnableVoicelines.Value;
            SuppressDeathPenaltyDuringSkip = true;

            Plugin.Log?.LogInfo($"Ending day via SkipShift. RemainingShiftsTillBoardRefresh -> {profile.RemainingShiftsTillBoardRefresh}");
            SaveProfileSafely();

            // 2. Use the game's real Hab unload -> LoadHabForPostShiftAsync flow to wake up in bed
            var sceneLoader = SceneLoader.Instance;
            if (sceneLoader != null)
            {
                if (_activeJobBoardView != null)
                {
                    _activeJobBoardView.Hide(true);
                }

                if (sUnloadHabMethod != null)
                {
                    Task unloadTask = null;
                    try
                    {
                        unloadTask = sUnloadHabMethod.Invoke(sceneLoader, null) as Task;
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log?.LogWarning($"UnloadHabScene invoke failed: {ex.Message}");
                    }

                    if (unloadTask != null)
                    {
                        float elapsed = 0f;
                        while (!unloadTask.IsCompleted && elapsed < 15f)
                        {
                            elapsed += Time.unscaledDeltaTime;
                            yield return null;
                        }

                        if (!unloadTask.IsCompleted)
                        {
                            Plugin.Log?.LogWarning("Timed out waiting for UnloadHabAndResumeShiftAsync_Step1_UnloadHabScene.");
                        }
                        else if (unloadTask.IsFaulted && unloadTask.Exception != null)
                        {
                            Plugin.Log?.LogWarning($"UnloadHabScene faulted: {unloadTask.Exception.GetBaseException().Message}");
                        }
                    }
                }

                yield return null;

                Plugin.Log?.LogInfo("Calling SceneLoader.LoadHabForPostShiftAsync() to refresh board and wake up in bed.");
                sceneLoader.LoadHabForPostShiftAsync();
                IsSkipping = false;
                yield break;
            }

            // Fallback if SceneLoader.Instance is unavailable
            Plugin.Log?.LogWarning("SceneLoader.Instance is null; falling back to inline ShiftCycleController.");
            var shiftCycle = FindObjectOfType<ShiftCycleController>(true);
            UIView uiView = shiftCycle != null && sShiftCycleViewRef != null ? sShiftCycleViewRef(shiftCycle) : null;
            if (shiftCycle != null && uiView != null)
            {
                if (!shiftCycle.gameObject.activeSelf) shiftCycle.gameObject.SetActive(true);
                if (!uiView.gameObject.activeSelf) uiView.gameObject.SetActive(true);
                uiView.transform.SetAsLastSibling();
                uiView.Show(false);
                yield return null;
                if (IsPendingSkipShiftInvoice && sRefreshEntriesMethod != null)
                {
                    sRefreshEntriesMethod.Invoke(shiftCycle, null);
                }
            }
            else
            {
                IsPendingSkipShiftInvoice = false;
                SuppressDeathPenaltyDuringSkip = false;
                ApplyPenaltyFallback(profile);
                SaveProfileSafely();
                if (board != null) board.ShowJobBoard();
            }

            IsSkipping = false;
            SkipShiftButtonController.RefreshVisuals(board);
        }

        private static void ApplyPenaltyFallback(PlayerProfile profile)
        {
            double penalty = Plugin.ConfigSettings != null ? Plugin.ConfigSettings.SickDayPenaltyAmount.Value : 100000.0;
            if (penalty <= 0.0 || profile?.DifficultyMode?.DebtInterestAsset == null || profile.CurrencyController == null) return;

            try
            {
                var debtAsset = profile.DifficultyMode.DebtInterestAsset.Data.Currency;
                if (debtAsset != null)
                {
                    var currency = profile.CurrencyController.GetCurrency(debtAsset.ID);
                    if (currency != null && Main.EventSystem != null)
                    {
                        Main.EventSystem.Post(CurrencyChangedEvent.Subtract(currency.CurrencyAssetID, (float)penalty));
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"Fallback penalty failed: {ex.Message}");
            }
        }

        public void SaveProfileSafely()
        {
            try
            {
                var pps = PlayerProfileService.Instance;
                if (pps != null && pps.ValidProfileLoaded())
                {
                    if (!pps.TrySavePlayerProfile(out string err))
                    {
                        Plugin.Log?.LogWarning($"Failed to save player profile after SkipShift: {err}");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"Exception saving player profile: {ex.Message}");
            }
        }
    }
}
