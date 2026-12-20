using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace JokiAutomation
{
    internal sealed class HardwareCompletionResult
    {
        public bool CommandAccepted { get; set; }
        public bool ExecutionCompleted { get; set; }
        public bool SshCommandSucceeded { get; set; }
        public bool HardwareStateConfirmed { get; set; }
        public bool Success { get; set; }
        public bool TimedOut { get; set; }
        public bool Cancelled { get; set; }
        public string Error { get; set; }
        public Exception Exception { get; set; }
    }

    public partial class Form1
    {
        internal static HardwareCompletionResult AudioEnqueuedResult()
        {
            return new HardwareCompletionResult { CommandAccepted = true };
        }

        internal static HardwareCompletionResult AudioEnqueueFailedResult(Exception exception)
        {
            return new HardwareCompletionResult { Error = exception?.Message, Exception = exception };
        }

        internal static HardwareCompletionResult AudioExecutionCompletedResult()
        {
            return new HardwareCompletionResult
            {
                CommandAccepted = true,
                ExecutionCompleted = true,
                SshCommandSucceeded = true,
                HardwareStateConfirmed = false,
                Success = true
            };
        }

        internal static HardwareCompletionResult AudioExecutionFailedResult(Exception exception)
        {
            return new HardwareCompletionResult
            {
                CommandAccepted = true,
                Error = exception?.Message,
                Exception = exception
            };
        }

        internal static void PublishSimulatedAudioCompletion(SceneTaskTicket ticket)
        {
            if (ticket == null) throw new ArgumentNullException(nameof(ticket));
            if (!ticket.AudioCompletion.TrySetResult(Task.CompletedTask))
            {
                throw new InvalidOperationException("Audio completion ticket was already assigned.");
            }
        }

        internal const int PredigtProfileIndex = 2;
        internal const int PredigtCommandId = 114;

        internal enum PredigtAudioSimulationMode
        {
            Disabled,
            Success,
            CommandFailed,
            Timeout,
            NoResponse,
            DelayThenSuccess,
            NeverStarted,
            PreStartCancelled,
            EmptyProfileName,
            ProfileListUnavailable,
            DuplicateProfile,
            PredigtProfileMissing,
            InvalidProfileIndex,
            AudioMixNull,
            InvalidCommandId,
            RasPiConfigurationMissing,
            RasPiLoginMissing,
            RasPiNoResponse,
            RasPiExitFailure
        }

        private static PredigtAudioSimulationMode _predigtAudioSimulationMode = PredigtAudioSimulationMode.Disabled;
        private static TimeSpan _predigtAudioSimulationDelay = TimeSpan.FromSeconds(30);

        internal static void ConfigurePredigtAudioSimulation(IReadOnlyCollection<string> args)
        {
            _predigtAudioSimulationMode = PredigtAudioSimulationMode.Disabled;

            if (args == null)
            {
                return;
            }

            foreach (string arg in args)
            {
                if (string.IsNullOrWhiteSpace(arg))
                {
                    continue;
                }

                int separator = arg.IndexOf('=');
                string modeText = separator >= 0 ? arg.Substring(separator + 1) : "Success";
                if (Enum.TryParse(modeText, true, out PredigtAudioSimulationMode mode)
                    && Enum.IsDefined(typeof(PredigtAudioSimulationMode), mode))
                {
                    _predigtAudioSimulationMode = mode;
                }
            }
        }

        internal static void ConfigurePredigtAudioSimulationDelay(TimeSpan delay)
        {
            _predigtAudioSimulationDelay = delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
        }

        internal static void ResetPredigtAudioSimulation()
        {
            _predigtAudioSimulationMode = PredigtAudioSimulationMode.Disabled;
            _predigtAudioSimulationDelay = TimeSpan.FromSeconds(30);
        }

        internal static PredigtAudioSimulationMode GetPredigtAudioSimulationMode()
        {
            return _predigtAudioSimulationMode;
        }

        internal static async Task<bool> ExecutePredigtAudioSimulationAsyncForTests(CancellationToken cancellationToken)
        {
            switch (_predigtAudioSimulationMode)
            {
                case PredigtAudioSimulationMode.Success:
                case PredigtAudioSimulationMode.DelayThenSuccess:
                    if (_predigtAudioSimulationMode == PredigtAudioSimulationMode.DelayThenSuccess)
                        await Task.Delay(_predigtAudioSimulationDelay, cancellationToken);
                    return true;
                case PredigtAudioSimulationMode.Timeout:
                    await Task.Delay(_predigtAudioSimulationDelay, cancellationToken);
                    return false;
                case PredigtAudioSimulationMode.EmptyProfileName:
                case PredigtAudioSimulationMode.ProfileListUnavailable:
                case PredigtAudioSimulationMode.PredigtProfileMissing:
                case PredigtAudioSimulationMode.InvalidProfileIndex:
                    return true;
                case PredigtAudioSimulationMode.CommandFailed:
                case PredigtAudioSimulationMode.NoResponse:
                case PredigtAudioSimulationMode.NeverStarted:
                case PredigtAudioSimulationMode.DuplicateProfile:
                case PredigtAudioSimulationMode.AudioMixNull:
                case PredigtAudioSimulationMode.InvalidCommandId:
                case PredigtAudioSimulationMode.RasPiConfigurationMissing:
                case PredigtAudioSimulationMode.RasPiLoginMissing:
                case PredigtAudioSimulationMode.RasPiNoResponse:
                case PredigtAudioSimulationMode.RasPiExitFailure:
                    return false;
                case PredigtAudioSimulationMode.PreStartCancelled:
                    cancellationToken.ThrowIfCancellationRequested();
                    return false;
                default:
                    return false;
            }
        }

        private async Task<bool> ApplyPredigtAudioSimulationAsync(
            string profileName,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(profileName, "Predigt", StringComparison.OrdinalIgnoreCase)
                || _predigtAudioSimulationMode == PredigtAudioSimulationMode.Disabled)
            {
                return false;
            }

            _logDat?.sendInfoMessage("[PREDIGT_AUDIO_BEGIN] Simulation=true");

            switch (_predigtAudioSimulationMode)
            {
                case PredigtAudioSimulationMode.EmptyProfileName:
                    _logDat?.sendInfoMessage("[PREDIGT_PROFILE_FALLBACK] Profile=Predigt Reason=EmptyProfileName ProfileIndex=2 CommandId=114");
                    _logDat?.sendInfoMessage("[PREDIGT_PROFILE_RESOLVED] Profile=Predigt ProfileIndex=2 CommandId=114 Fallback=true");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_EXECUTE] Profile=Predigt Command=30 ID=114");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=0 Mode=EmptyProfileNameFallback ExecuteReached=true");
                    return true;

                case PredigtAudioSimulationMode.ProfileListUnavailable:
                    _logDat?.sendInfoMessage("[PREDIGT_PROFILE_FALLBACK] Profile=Predigt Reason=ProfileListUnavailable ProfileIndex=2 CommandId=114");
                    _logDat?.sendInfoMessage("[PREDIGT_PROFILE_RESOLVED] Profile=Predigt ProfileIndex=2 CommandId=114 Fallback=true");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_EXECUTE] Profile=Predigt Command=30 ID=114");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=0 Mode=ProfileListUnavailableFallback ExecuteReached=true");
                    return true;

                case PredigtAudioSimulationMode.PredigtProfileMissing:
                    _logDat?.sendInfoMessage("[PREDIGT_PROFILE_FALLBACK] Profile=Predigt Reason=ProfileMissing ProfileIndex=2 CommandId=114");
                    _logDat?.sendInfoMessage("[PREDIGT_PROFILE_RESOLVED] Profile=Predigt ProfileIndex=2 CommandId=114 Fallback=true");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_EXECUTE] Profile=Predigt Command=30 ID=114");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=0 Mode=PredigtProfileMissingFallback ExecuteReached=true");
                    return true;

                case PredigtAudioSimulationMode.InvalidProfileIndex:
                    _logDat?.sendInfoMessage("[PREDIGT_PROFILE_FALLBACK] Profile=Predigt Reason=InvalidProfileIndex ProfileIndex=2 CommandId=114");
                    _logDat?.sendInfoMessage("[PREDIGT_PROFILE_RESOLVED] Profile=Predigt ProfileIndex=2 CommandId=114 Fallback=true");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_EXECUTE] Profile=Predigt Command=30 ID=114");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=0 Mode=InvalidProfileIndexFallback ExecuteReached=true");
                    return true;

                case PredigtAudioSimulationMode.DuplicateProfile:
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_INVALID_PROFILE] Profile=Predigt Reason=DuplicateProfile ExecuteReached=false");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=DuplicateProfile ExecuteReached=false");
                    return false;

                case PredigtAudioSimulationMode.AudioMixNull:
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_MIX_NULL] Profile=Predigt ProfileIndex=2 CommandId=114");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=AudioMixNull ExecuteReached=false");
                    return false;

                case PredigtAudioSimulationMode.InvalidCommandId:
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_INVALID_COMMAND] Profile=Predigt ProfileIndex=2 CommandId=Invalid");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=InvalidCommandId ExecuteReached=false");
                    return false;

                case PredigtAudioSimulationMode.RasPiConfigurationMissing:
                case PredigtAudioSimulationMode.RasPiLoginMissing:
                case PredigtAudioSimulationMode.RasPiNoResponse:
                case PredigtAudioSimulationMode.RasPiExitFailure:
                case PredigtAudioSimulationMode.CommandFailed:
                case PredigtAudioSimulationMode.NoResponse:
                case PredigtAudioSimulationMode.Timeout:
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_PROFILE] Profile=Predigt Index=2 Command=114 ExecuteReached=true Command114Generated=true");
                    _logDat?.sendInfoMessage("[PREDIGT_AUDIO_EXECUTE] Profile=Predigt Command=30 ID=114");
                    break;
            }

            _logDat?.sendInfoMessage("[PREDIGT_AUDIO_PROFILE] Profile=Predigt Index=2 Command=114");

            try
            {
                switch (_predigtAudioSimulationMode)
                {
                    case PredigtAudioSimulationMode.Success:
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=0 Mode=Success");
                        return true;

                    case PredigtAudioSimulationMode.CommandFailed:
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=CommandFailed");
                        return false;

                    case PredigtAudioSimulationMode.NoResponse:
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=NoResponse");
                        return false;

                    case PredigtAudioSimulationMode.Timeout:
                        await Task.Delay(_predigtAudioSimulationDelay, cancellationToken);
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=Timeout");
                        return false;

                    case PredigtAudioSimulationMode.DelayThenSuccess:
                        await Task.Delay(_predigtAudioSimulationDelay, cancellationToken);
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=0 Mode=DelayThenSuccess");
                        return true;

                    case PredigtAudioSimulationMode.NeverStarted:
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=NeverStarted ExecuteReached=false");
                        return false;

                    case PredigtAudioSimulationMode.PreStartCancelled:
                        cancellationToken.ThrowIfCancellationRequested();
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=6 Mode=PreStartCancelled ExecuteReached=false");
                        return false;

                    case PredigtAudioSimulationMode.RasPiConfigurationMissing:
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=RasPiConfigurationMissing ExecuteReached=true Command114Generated=true");
                        return false;
                    case PredigtAudioSimulationMode.RasPiLoginMissing:
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=RasPiLoginMissing ExecuteReached=true Command114Generated=true");
                        return false;
                    case PredigtAudioSimulationMode.RasPiNoResponse:
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=RasPiNoResponse ExecuteReached=true Command114Generated=true");
                        return false;
                    case PredigtAudioSimulationMode.RasPiExitFailure:
                        _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=1 Mode=RasPiExitFailure ExecuteReached=true Command114Generated=true");
                        return false;
                }

                return false;
            }
            catch (OperationCanceledException)
            {
                _logDat?.sendInfoMessage("[PREDIGT_AUDIO_END] ExitCode=6 Mode=Cancelled");
                throw;
            }
        }

        private void LogAudioProfileListState(string requestedProfile)
        {
            int selectedIndex = listBox4?.SelectedIndex ?? -1;
            string selectedItem = listBox4?.SelectedItem?.ToString() ?? "<null>";
            int itemCount = listBox4?.Items.Count ?? 0;

            _logDat?.sendInfoMessage(
                $"JokiAutomation\n[AUDIO_PROFILE_LIST] Requested='{requestedProfile}' Count={itemCount} SelectedIndex={selectedIndex} SelectedItem='{selectedItem}' RequestId='{_activeCommandRequestId.Value}'");

            if (listBox4 == null)
            {
                return;
            }

            for (int i = 0; i < listBox4.Items.Count; i++)
            {
                string item = listBox4.Items[i]?.ToString() ?? "<null>";
                _logDat?.sendInfoMessage($"JokiAutomation\n[AUDIO_PROFILE_ITEM] Index={i} Name='{item}' RequestId='{_activeCommandRequestId.Value}'");
            }
        }

        private async Task<bool> ApplyAudioProfileByNameAsync(
            string profileName,
            TimeSpan? postSendDelay = null,
            CancellationToken cancellationToken = default,
            bool waitForCompletion = true,
            SceneTaskTicket sceneTaskTicket = null)
        {
            _logDat?.sendInfoMessage($"[AUDIO] PROFILE_BEGIN Profile=\"{profileName}\" Source=\"CLI_NAME\"");

            if (_predigtAudioSimulationMode != PredigtAudioSimulationMode.Disabled
                && string.Equals(profileName, "Predigt", StringComparison.OrdinalIgnoreCase))
            {
                bool simulatedSuccess = await ApplyPredigtAudioSimulationAsync(profileName, cancellationToken);
                if (simulatedSuccess && !waitForCompletion && sceneTaskTicket != null)
                {
                    PublishSimulatedAudioCompletion(sceneTaskTicket);
                }
                return simulatedSuccess;
            }

            LogAudioProfileListState(profileName);

            if (string.IsNullOrWhiteSpace(profileName))
            {
                if (string.Equals(profileName, "Predigt", StringComparison.OrdinalIgnoreCase))
                {
                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_AUDIO_CLASS] Class=A Reason=EmptyProfileName");
                }
                _logDat?.sendInfoMessage("JokiAutomation\nTonprofil ist leer.");
                return false;
            }

            if (string.Equals(profileName, "Predigt", StringComparison.OrdinalIgnoreCase)
                && (listBox4 == null || listBox4.Items.Count == 0))
            {
                _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_PROFILE_FALLBACK] Profile=Predigt Reason=ProfileListUnavailable ProfileIndex=2 CommandId=114");
                return await SendAudioProfileAsync(PredigtProfileIndex, "CLI_NAME_FALLBACK", profileName, postSendDelay, cancellationToken, waitForCompletion, sceneTaskTicket);
            }

            if (listBox4 == null || listBox4.Items.Count == 0)
            {
                _logDat?.sendInfoMessage("JokiAutomation\nTonprofil-Liste ist nicht verfügbar.");
                return false;
            }

            int profileIndex = -1;
            for (int i = 0; i < listBox4.Items.Count; i++)
            {
                string itemText = listBox4.Items[i]?.ToString();
                if (!string.Equals(itemText, profileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (profileIndex >= 0)
                {
                    if (string.Equals(profileName, "Predigt", StringComparison.OrdinalIgnoreCase))
                    {
                        _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_AUDIO_CLASS] Class=A Reason=DuplicateProfile");
                    }
                    _logDat?.sendInfoMessage($"JokiAutomation\nMehrdeutiges Tonprofil '{profileName}' in Profilliste erkannt.");
                    return false;
                }

                profileIndex = i;
            }

            if (profileIndex < 0)
            {
                if (string.Equals(profileName, "Predigt", StringComparison.OrdinalIgnoreCase))
                {
                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_PROFILE_FALLBACK] Profile=Predigt Reason=ProfileMissing ProfileIndex=2 CommandId=114");
                    return await SendAudioProfileAsync(PredigtProfileIndex, "CLI_NAME_FALLBACK", profileName, postSendDelay, cancellationToken, waitForCompletion, sceneTaskTicket);
                }

                _logDat?.sendInfoMessage($"JokiAutomation\nTonprofil '{profileName}' nicht gefunden.");
                return false;
            }

            return await SendAudioProfileAsync(profileIndex, "CLI_NAME", profileName, postSendDelay, cancellationToken, waitForCompletion, sceneTaskTicket);
        }

        private async Task<bool> ApplyAudioProfileByIndexAsync(
            int profileIndex,
            TimeSpan? postSendDelay = null,
            CancellationToken cancellationToken = default)
        {
            string requestedName = listBox4 != null && profileIndex >= 0 && profileIndex < listBox4.Items.Count
                ? (listBox4.Items[profileIndex]?.ToString() ?? "<null>")
                : "<invalid>";

            _logDat?.sendInfoMessage($"[AUDIO] PROFILE_BEGIN Profile=\"{requestedName}\" Source=\"GUI_INDEX\"");
            LogAudioProfileListState(requestedName);

            return await SendAudioProfileAsync(profileIndex, "GUI_INDEX", requestedName, postSendDelay, cancellationToken, waitForCompletion: true);
        }

        private async Task<bool> SendAudioProfileAsync(
            int profileIndex,
            string source,
            string requestedName,
            TimeSpan? postSendDelay = null,
            CancellationToken cancellationToken = default,
            bool waitForCompletion = true,
            SceneTaskTicket sceneTaskTicket = null)
        {
            TimeSpan effectiveDelay = postSendDelay ?? TimeSpan.FromMilliseconds(500);
            bool predigtAudioExecuteStarted = false;

            try
            {
                if (listBox4 == null || listBox4.Items.Count == 0)
                {
                    if (!string.Equals(requestedName, "Predigt", StringComparison.OrdinalIgnoreCase)
                        || profileIndex != PredigtProfileIndex)
                    {
                        _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_INVALID_PROFILE] Profile=Predigt ProfileListUnavailable=true");
                        return false;
                    }

                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_PROFILE_FALLBACK] Profile=Predigt Reason=ProfileListUnavailable ProfileIndex=2 CommandId=114");
                }
                else if (profileIndex < 0 || profileIndex >= listBox4.Items.Count)
                {
                    if (string.Equals(requestedName, "Predigt", StringComparison.OrdinalIgnoreCase))
                    {
                        profileIndex = PredigtProfileIndex;
                        _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_PROFILE_FALLBACK] Profile=Predigt Reason=InvalidProfileIndex ProfileIndex=2 CommandId=114");
                    }
                    else
                    {
                        _logDat?.sendInfoMessage($"JokiAutomation\n[PREDIGT_INVALID_PROFILE] Profile={requestedName} ProfileIndex={profileIndex}");
                        return false;
                    }
                }

                if (listBox4 != null && listBox4.Items.Count > profileIndex)
                {
                    listBox4.SelectedIndex = profileIndex;
                }
                else if (string.Equals(requestedName, "Predigt", StringComparison.OrdinalIgnoreCase))
                {
                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_PROFILE_FALLBACK] Profile=Predigt Reason=NoListSelection ProfileIndex=2 CommandId=114");
                }
                else
                {
                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_INVALID_PROFILE] Profile=Predigt ProfileIndex=Invalid");
                    return false;
                }

                if (_audioMix?.audioProfile != null)
                {
                    trackBar1.Value = _audioMix.audioProfile[profileIndex, 0];
                    trackBar2.Value = _audioMix.audioProfile[profileIndex, 1];
                    trackBar3.Value = _audioMix.audioProfile[profileIndex, 2];
                    trackBar4.Value = _audioMix.audioProfile[profileIndex, 3];
                }

                if (_audioMix == null)
                {
                    if (string.Equals(requestedName, "Predigt", StringComparison.OrdinalIgnoreCase))
                    {
                        _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_AUDIO_MIX_NULL] Profile=Predigt ProfileIndex=2 CommandId=114");
                    }
                    else
                    {
                        _logDat?.sendInfoMessage("JokiAutomation\nAudioMix ist nicht initialisiert.");
                    }
                    return false;
                }

                int commandID = AudioMix.AM_PROFILE + profileIndex;
                if (string.Equals(requestedName, "Predigt", StringComparison.OrdinalIgnoreCase))
                {
                    if (profileIndex != PredigtProfileIndex || commandID != PredigtCommandId)
                    {
                        _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_AUDIO_INVALID_COMMAND] Profile=Predigt ProfileIndex=" + profileIndex + " CommandId=" + commandID);
                        return false;
                    }

                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_PROFILE_RESOLVED] Profile=Predigt ProfileIndex=2 CommandId=114");
                }
                else if (commandID < 0)
                {
                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_AUDIO_INVALID_COMMAND] Profile=" + requestedName + " CommandId=" + commandID);
                    return false;
                }
                _logDat?.sendInfoMessage(
                    $"JokiAutomation\n[AUDIO_PROFILE_RESOLVED] Requested='{requestedName}' Source='{source}' ProfileIndex={profileIndex} CommandID={commandID} RequestId='{_activeCommandRequestId.Value}'");
                _logDat?.sendInfoMessage(
                    $"JokiAutomation\n[AUDIO_DISPATCH] Command=30 ID={commandID} RequestId='{_activeCommandRequestId.Value}' WaitForCompletion={waitForCompletion}");

                if (waitForCompletion)
                {
                    _logDat?.sendInfoMessage(
                        $"[PREDIGT_AUDIO_PROFILE_RESOLVE] Profile=Predigt ProfileIndex={profileIndex} Command114Generated=true");
                    _logDat?.sendInfoMessage(
                        $"[PREDIGT_AUDIO_EXECUTE] Profile=Predigt Command=30 ID={commandID} RequestId='{_activeCommandRequestId.Value}'");
                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_AUDIO_CLASS] Class=B Reason=RasPiExecuteAsyncPending Command=30 Id=114");
                    predigtAudioExecuteStarted = true;
                    await _audioMix.ExecuteAudioAsync(commandID, cancellationToken);

                    cancellationToken.ThrowIfCancellationRequested();
                    await Task.Delay(effectiveDelay, cancellationToken);

                    _logDat?.sendInfoMessage($"JokiAutomation\nTonprofil auf {requestedName} gesetzt");
                    _logDat?.sendInfoMessage($"[AUDIO] PROFILE_SUCCESS Profile=\"{requestedName}\" Source=\"{source}\"");
                    _logDat?.sendInfoMessage($"[AUDIO_PROFILE_COMPLETED] Profile=\"{requestedName}\" Source=\"{source}\" Result=\"Success\"");
                    Debug.WriteLine($"SendAudioProfileAsync END: index={profileIndex}, profile='{requestedName}', source='{source}', mode=awaited");
                    return true;
                }

                cancellationToken.ThrowIfCancellationRequested();
                DateTime queuedAtUtc = DateTime.UtcNow;
                Task completionTask = QueueAudioProfileDispatch(commandID, requestedName, source, effectiveDelay, _activeCommandRequestId.Value, queuedAtUtc, cancellationToken);
                if (sceneTaskTicket == null)
                {
                    _pendingAudioCompletionTask = completionTask;
                }
                else if (!sceneTaskTicket.AudioCompletion.TrySetResult(completionTask))
                {
                    throw new InvalidOperationException("Audio completion ticket was already assigned.");
                }
                _logDat?.sendInfoMessage(
                    $"JokiAutomation\n[AUDIO_DISPATCH_QUEUED] Command=30 ID={commandID} RequestId='{_activeCommandRequestId.Value}' QueuedAtUtc='{queuedAtUtc:O}'");
                _logDat?.sendInfoMessage(
                    $"JokiAutomation\n[PIPE_PARALLEL] AudioQueued RequestId='{_activeCommandRequestId.Value}' Profile='{requestedName}' CommandId={commandID} VisualMayProceed=True");
                return true;
            }
            catch (OperationCanceledException)
            {
                if (string.Equals(requestedName, "Predigt", StringComparison.OrdinalIgnoreCase)
                    && !predigtAudioExecuteStarted)
                {
                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_AUDIO_CLASS] Class=A Reason=BeforeRasPiExecuteAsync");
                }
                _logDat?.sendInfoMessage($"JokiAutomation\nTonprofil '{requestedName}' abgebrochen.");
                _logDat?.sendInfoMessage($"[AUDIO_PROFILE_COMPLETED] Profile=\"{requestedName}\" Source=\"{source}\" Result=\"Canceled\"");
                throw;
            }
            catch (Exception ex)
            {
                if (string.Equals(requestedName, "Predigt", StringComparison.OrdinalIgnoreCase)
                    && !predigtAudioExecuteStarted)
                {
                    _logDat?.sendInfoMessage("JokiAutomation\n[PREDIGT_AUDIO_CLASS] Class=A Reason=BeforeRasPiExecuteAsync");
                }
                _logDat?.sendInfoMessage($"JokiAutomation\nTonprofil-Fehler: {ex.Message}");
                _logDat?.sendInfoMessage($"[AUDIO] PROFILE_FAILED Profile=\"{requestedName}\" Source=\"{source}\" Error=\"{ex.Message}\"");
                _logDat?.sendInfoMessage($"[AUDIO_PROFILE_COMPLETED] Profile=\"{requestedName}\" Source=\"{source}\" Result=\"Failed\"");
                throw;
            }
        }

        private Task<bool> ApplyAudioProfileAsync(
            string profileName,
            TimeSpan? postSendDelay = null,
            CancellationToken cancellationToken = default)
        {
            return ApplyAudioProfileByNameAsync(profileName, postSendDelay, cancellationToken);
        }

        /// <summary>
        /// Queues an audio profile dispatch and immediately returns once the job is
        /// enqueued onto the shared background pipeline, WITHOUT waiting for it to
        /// complete. This preserves parallelism with the visual/PTZ/ATEM work that the
        /// caller performs right after this returns. The completion Task of THIS specific
        /// audio segment is exposed via <see cref="_pendingAudioCompletionTask"/> so that
        /// CommandInterpreterAsync can await it once, at the actual CLI lifecycle end
        /// point (after all parallel work of the command has finished), before reporting
        /// success.
        /// </summary>
        private Task<bool> QueueAudioProfileByNameAsync(
            string profileName,
            TimeSpan? postSendDelay = null,
            CancellationToken cancellationToken = default)
        {
            return ApplyAudioProfileByNameAsync(profileName, postSendDelay, cancellationToken, waitForCompletion: false);
        }

        /// <summary>
        /// Queues an audio profile dispatch onto the shared, serialized background pipeline
        /// (_audioPipelineTail) so that audio for different commands never races against
        /// itself, while still running in parallel to the visual/PTZ/ATEM work of the
        /// calling command. Returns the Task representing THIS specific audio segment so
        /// that callers that need a correctness guarantee (e.g. the CLI/CommandInterpreter
        /// path) can await it for completion/failure, without having to drain the whole
        /// shared pipeline and without breaking the shared tail on failure.
        /// </summary>
        private Task QueueAudioProfileDispatch(
            int commandID,
            string requestedName,
            string source,
            TimeSpan postSendDelay,
            string requestId,
            DateTime queuedAtUtc,
            CancellationToken cancellationToken)
        {
            var segmentCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            lock (_audioPipelineSync)
            {
                _audioPipelineTail = _audioPipelineTail.ContinueWith(async _ =>
                {
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        _logDat?.sendInfoMessage(
                            $"JokiAutomation\n[PIPE_PARALLEL] AudioBackgroundStart RequestId='{requestId}' Profile='{requestedName}' CommandId={commandID} DelaySinceQueueMs={(int)(DateTime.UtcNow - queuedAtUtc).TotalMilliseconds}");

                        await _audioMix.ExecuteAudioAsync(commandID, cancellationToken);
                        await Task.Delay(postSendDelay, cancellationToken);
                        _logDat?.sendInfoMessage(
                            $"JokiAutomation\n[AUDIO_PROFILE_COMPLETED] Profile=\"{requestedName}\" Source=\"{source}\" RequestId='{requestId}' Result=\"SuccessBackground\"");
                        _logDat?.sendInfoMessage(
                            $"JokiAutomation\n[PIPE_PARALLEL] AudioBackgroundCompleted RequestId='{requestId}' Profile='{requestedName}' CommandId={commandID}");
                        segmentCompletion.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        _logDat?.sendInfoMessage(
                            $"JokiAutomation\n[AUDIO] PROFILE_FAILED Profile=\"{requestedName}\" Source=\"{source}\" RequestId='{requestId}' Error=\"{ex.Message}\"");
                        _logDat?.sendInfoMessage(
                            $"JokiAutomation\n[AUDIO_PROFILE_COMPLETED] Profile=\"{requestedName}\" Source=\"{source}\" RequestId='{requestId}' Result=\"FailedBackground\"");
                        // Do not fault the shared pipeline tail - subsequent queued profiles
                        // must still run. The failure is surfaced via segmentCompletion only.
                        segmentCompletion.TrySetException(ex);
                    }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            }

            return segmentCompletion.Task;
        }

        /// <summary>
        /// Awaits (and clears) the completion Task of the most recently queued audio
        /// segment, if any. Consuming it here - once, at the end of
        /// CommandInterpreterAsync - lets audio run in parallel with the visual/PTZ/ATEM
        /// work of the current command while still ensuring the CLI only reports success
        /// once that audio request has actually finished; an audio failure/exception
        /// propagates to the caller (and thus into CommandExitCodes.CommandFailed).
        /// </summary>
        private async Task AwaitPendingAudioCompletionAsync()
        {
            Task audioCompletionTask = Interlocked.Exchange(ref _pendingAudioCompletionTask, null);
            if (audioCompletionTask != null)
            {
                await audioCompletionTask.ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Phase 2C: explicit, fully-awaitable audio execution hook for the "Predigt" scene used by the
        /// ScenePlan/CommandDispatcher AudioCommand executor. Unlike <see cref="QueueAudioProfileByNameAsync"/>
        /// (which only enqueues onto the shared, serialized background pipeline and lets
        /// CommandInterpreterAsync await completion later, once, via
        /// <see cref="AwaitPendingAudioCompletionAsync"/>), this delegates to the existing production
        /// <see cref="ApplyAudioProfileByNameAsync"/> with waitForCompletion:true, so the returned Task
        /// itself represents the full Queue/Start -> RasPiExecuteAsync -> SSH result -> completion/exception
        /// chain. This does not introduce a second audio queue or a second completion mechanism - it reuses
        /// the same existing production method/branch that ApplyAudioProfileByNameAsync(waitForCompletion:true)
        /// already uses today (e.g. for GUI_INDEX), and leaves the shared _audioPipelineTail serialization
        /// used by the (unchanged) LegacyCommand/CommandInterpreterAsync path fully intact.
        /// Must only be used by a migrated scene's ScenePlan/dispatcher path, never together with
        /// AwaitPendingAudioCompletionAsync for the same request (no double completion barrier).
        /// </summary>
        internal Task<bool> ExecutePredigtAudioAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteSceneAudioProfileAsync("Predigt", cancellationToken);
        }

        /// <summary>
        /// Phase 2D: generalized form of <see cref="ExecutePredigtAudioAsync"/> for every migrated
        /// ScenePlan AudioCommand (Predigt, Gebet, BandMulti, LesungMulti). All four scenes use exactly
        /// the same technical audio execution (the production <see cref="ApplyAudioProfileByNameAsync"/>
        /// path with waitForCompletion:true) and only differ by the profile name that is looked up in
        /// listBox4. No new audio queue/completion mechanism is introduced; this still reuses the same
        /// production branch/serialization as GUI_INDEX and leaves the legacy
        /// QueueAudioProfileByNameAsync/AwaitPendingAudioCompletionAsync path fully untouched.
        /// </summary>
        internal Task<bool> ExecuteSceneAudioProfileAsync(string profileName, CancellationToken cancellationToken = default)
        {
            return ApplyAudioProfileByNameAsync(profileName, postSendDelay: null, cancellationToken, waitForCompletion: true);
        }

        internal Task<bool> QueueSceneAudioProfileAsync(string profileName, SceneTaskTicket ticket, CancellationToken cancellationToken)
        {
            if (ticket == null) throw new ArgumentNullException(nameof(ticket));
            return ApplyAudioProfileByNameAsync(profileName, postSendDelay: null, cancellationToken, waitForCompletion: false, sceneTaskTicket: ticket);
        }

        internal async Task AwaitSceneAudioCompletionAsync(
            SceneTaskTicket ticket,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (ticket == null) throw new ArgumentNullException(nameof(ticket));
            Task completion = await AwaitWithTimeoutAndCancellation(ticket.AudioCompletion.Task, timeout, cancellationToken).ConfigureAwait(false);
            await AwaitWithTimeoutAndCancellation(completion, timeout, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<T> AwaitWithTimeoutAndCancellation<T>(
            Task<T> task,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (task == null) throw new ArgumentNullException(nameof(task));
            await AwaitWithTimeoutAndCancellation((Task)task, timeout, cancellationToken).ConfigureAwait(false);
            return await task.ConfigureAwait(false);
        }

        private static async Task AwaitWithTimeoutAndCancellation(
            Task task,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (task == null) throw new ArgumentNullException(nameof(task));
            if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));

            cancellationToken.ThrowIfCancellationRequested();
            Task timeoutTask = Task.Delay(timeout);
            Task cancellationTask = Task.Delay(Timeout.Infinite, cancellationToken);
            Task completed = await Task.WhenAny(task, timeoutTask, cancellationTask).ConfigureAwait(false);
            if (completed == task)
            {
                await task.ConfigureAwait(false);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("Audio completion did not finish within the configured timeout.");
        }
    }
}
