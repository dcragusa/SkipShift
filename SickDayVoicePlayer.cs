using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using BBI.Unity.Game;
using Carbon.Core.Events;
using HarmonyLib;
using UnityEngine;

namespace SkipShift
{
    internal static class WavLoader
    {
        public struct WavHeaderInfo
        {
            public int Channels;
            public int SampleRate;
            public int BitsPerSample;
            public int SampleCountPerChannel;
            public float DurationSeconds;
        }

        public class WavData
        {
            public WavHeaderInfo Info;
            public byte[] PcmBytes;
        }

        public static WavData LoadPcm16WavData(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            byte[] bytes = File.ReadAllBytes(filePath);
            if (!TryParsePcm16(bytes, out var info, out byte[] pcmBytes))
            {
                return null;
            }

            return new WavData
            {
                Info = info,
                PcmBytes = pcmBytes
            };
        }

        public static bool TryInspectHeader(string filePath, out WavHeaderInfo info)
        {
            info = default;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
            byte[] bytes = File.ReadAllBytes(filePath);
            return TryParsePcm16(bytes, out info, out _);
        }

        private static bool TryParsePcm16(byte[] bytes, out WavHeaderInfo info, out byte[] pcmBytes)
        {
            info = default;
            pcmBytes = null;
            if (bytes == null || bytes.Length < 44) return false;

            if (Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" ||
                Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
            {
                return false;
            }

            int channels = 0;
            int sampleRate = 0;
            int bitsPerSample = 0;
            int audioFormat = 0;
            int dataOffset = -1;
            int dataSize = 0;

            int pos = 12;
            while (pos + 8 <= bytes.Length)
            {
                string chunkId = Encoding.ASCII.GetString(bytes, pos, 4);
                int chunkSize = BitConverter.ToInt32(bytes, pos + 4);
                int payloadStart = pos + 8;

                if (chunkSize < 0 || payloadStart + chunkSize > bytes.Length)
                {
                    break;
                }

                if (chunkId == "fmt " && chunkSize >= 16)
                {
                    audioFormat = BitConverter.ToInt16(bytes, payloadStart);
                    channels = BitConverter.ToInt16(bytes, payloadStart + 2);
                    sampleRate = BitConverter.ToInt32(bytes, payloadStart + 4);
                    bitsPerSample = BitConverter.ToInt16(bytes, payloadStart + 14);
                }
                else if (chunkId == "data")
                {
                    dataOffset = payloadStart;
                    dataSize = chunkSize;
                    break;
                }

                // RIFF chunks are word-aligned (even byte boundary)
                pos = payloadStart + chunkSize + (chunkSize & 1);
            }

            if (audioFormat != 1 || channels <= 0 || sampleRate <= 0 || bitsPerSample != 16 || dataOffset < 0 || dataSize <= 1)
            {
                return false;
            }

            int alignedSize = dataSize - (dataSize & 1);
            pcmBytes = new byte[alignedSize];
            Buffer.BlockCopy(bytes, dataOffset, pcmBytes, 0, alignedSize);

            int totalSamples = alignedSize / 2;
            int perChannel = totalSamples / channels;
            info = new WavHeaderInfo
            {
                Channels = channels,
                SampleRate = sampleRate,
                BitsPerSample = bitsPerSample,
                SampleCountPerChannel = perChannel,
                DurationSeconds = (float)perChannel / sampleRate
            };
            return true;
        }
    }

    internal static class WinMmWavPlayer
    {
        private const uint WAVE_MAPPER = unchecked((uint)-1);
        private const uint CALLBACK_NULL = 0x00000000;
        private const uint WHDR_DONE = 0x00000001;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        private static extern int waveOutOpen(
            out IntPtr phwo,
            uint uDeviceID,
            ref WAVEFORMATEX pwfx,
            IntPtr dwCallback,
            IntPtr dwInstance,
            uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveOutReset(IntPtr hwo);

        [DllImport("winmm.dll")]
        private static extern int waveOutClose(IntPtr hwo);

        private static readonly int sFlagsOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags");
        private static readonly int sWaveHdrSize = Marshal.SizeOf(typeof(WAVEHDR));
        private static readonly object sSync = new object();

        private static int sPlaybackGeneration;
        private static IntPtr sActiveHandle = IntPtr.Zero;

        public static void Play(WavLoader.WavData wav, float volume)
        {
            if (wav == null || wav.PcmBytes == null || wav.PcmBytes.Length == 0) return;

            float clampedVol = Mathf.Clamp(volume, 0f, 2f);
            byte[] scaledPcm = ScalePcm16(wav.PcmBytes, clampedVol);

            int gen;
            lock (sSync)
            {
                sPlaybackGeneration++;
                gen = sPlaybackGeneration;
                if (sActiveHandle != IntPtr.Zero)
                {
                    try { waveOutReset(sActiveHandle); }
                    catch { }
                }
            }

            var thread = new Thread(() => PlayWorker(wav.Info, scaledPcm, gen))
            {
                IsBackground = true,
                Name = "SkipShift.WinMmWavPlayer"
            };
            thread.Start();
        }

        public static void Stop()
        {
            lock (sSync)
            {
                sPlaybackGeneration++;
                if (sActiveHandle != IntPtr.Zero)
                {
                    try { waveOutReset(sActiveHandle); }
                    catch { }
                }
            }
        }

        private static byte[] ScalePcm16(byte[] src, float volume)
        {
            byte[] dst = new byte[src.Length];
            if (Mathf.Approximately(volume, 1f))
            {
                Buffer.BlockCopy(src, 0, dst, 0, src.Length);
                return dst;
            }

            for (int i = 0; i + 1 < src.Length; i += 2)
            {
                short sample = (short)(src[i] | (src[i + 1] << 8));
                int scaled = Mathf.RoundToInt(sample * volume);
                if (scaled > short.MaxValue) scaled = short.MaxValue;
                else if (scaled < short.MinValue) scaled = short.MinValue;
                short clamped = (short)scaled;
                dst[i] = (byte)(clamped & 0xFF);
                dst[i + 1] = (byte)((clamped >> 8) & 0xFF);
            }
            return dst;
        }

        private static void PlayWorker(WavLoader.WavHeaderInfo info, byte[] pcmBytes, int generation)
        {
            IntPtr hWaveOut = IntPtr.Zero;
            IntPtr pHdr = IntPtr.Zero;
            GCHandle pcmPin = default;
            bool pinned = false;
            bool prepared = false;

            try
            {
                lock (sSync)
                {
                    if (generation != sPlaybackGeneration) return;
                }

                ushort blockAlign = (ushort)(info.Channels * (info.BitsPerSample / 8));
                var fmt = new WAVEFORMATEX
                {
                    wFormatTag = 1,
                    nChannels = (ushort)info.Channels,
                    nSamplesPerSec = (uint)info.SampleRate,
                    nAvgBytesPerSec = (uint)(info.SampleRate * blockAlign),
                    nBlockAlign = blockAlign,
                    wBitsPerSample = (ushort)info.BitsPerSample,
                    cbSize = 0
                };

                int res = waveOutOpen(out hWaveOut, WAVE_MAPPER, ref fmt, IntPtr.Zero, IntPtr.Zero, CALLBACK_NULL);
                if (res != 0 || hWaveOut == IntPtr.Zero)
                {
                    Plugin.Log?.LogWarning($"WinMmWavPlayer: waveOutOpen failed with MMRESULT={res}.");
                    return;
                }

                lock (sSync)
                {
                    if (generation != sPlaybackGeneration)
                    {
                        waveOutClose(hWaveOut);
                        hWaveOut = IntPtr.Zero;
                        return;
                    }
                    sActiveHandle = hWaveOut;
                }

                pcmPin = GCHandle.Alloc(pcmBytes, GCHandleType.Pinned);
                pinned = true;

                pHdr = Marshal.AllocHGlobal(sWaveHdrSize);
                var hdr = new WAVEHDR
                {
                    lpData = pcmPin.AddrOfPinnedObject(),
                    dwBufferLength = (uint)pcmBytes.Length,
                    dwBytesRecorded = 0,
                    dwUser = IntPtr.Zero,
                    dwFlags = 0,
                    dwLoops = 0,
                    lpNext = IntPtr.Zero,
                    reserved = IntPtr.Zero
                };
                Marshal.StructureToPtr(hdr, pHdr, false);

                res = waveOutPrepareHeader(hWaveOut, pHdr, sWaveHdrSize);
                if (res != 0)
                {
                    Plugin.Log?.LogWarning($"WinMmWavPlayer: waveOutPrepareHeader failed with MMRESULT={res}.");
                    return;
                }
                prepared = true;

                res = waveOutWrite(hWaveOut, pHdr, sWaveHdrSize);
                if (res != 0)
                {
                    Plugin.Log?.LogWarning($"WinMmWavPlayer: waveOutWrite failed with MMRESULT={res}.");
                    return;
                }

                int maxWaitMs = Math.Max(2000, (int)(info.DurationSeconds * 1000f) + 2000);
                int waitedMs = 0;
                while (waitedMs < maxWaitMs)
                {
                    lock (sSync)
                    {
                        if (generation != sPlaybackGeneration) break;
                    }

                    int flags = Marshal.ReadInt32(pHdr, sFlagsOffset);
                    if ((flags & WHDR_DONE) != 0) break;

                    Thread.Sleep(25);
                    waitedMs += 25;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"WinMmWavPlayer playback exception: {ex.Message}");
            }
            finally
            {
                lock (sSync)
                {
                    if (sActiveHandle == hWaveOut)
                    {
                        sActiveHandle = IntPtr.Zero;
                    }
                }

                if (hWaveOut != IntPtr.Zero)
                {
                    try { waveOutReset(hWaveOut); } catch { }
                    if (prepared && pHdr != IntPtr.Zero)
                    {
                        try { waveOutUnprepareHeader(hWaveOut, pHdr, sWaveHdrSize); } catch { }
                    }
                    try { waveOutClose(hWaveOut); } catch { }
                }

                if (pHdr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(pHdr);
                }

                if (pinned)
                {
                    pcmPin.Free();
                }
            }
        }
    }

    internal static class SickDayVoicePlayer
    {
        private class SickDayLine
        {
            public string FileName;
            public string SubtitleText;
        }

        private static readonly SickDayLine[] Lines =
        {
            new SickDayLine
            {
                FileName = "sickday_01.wav",
                SubtitleText = "Good morning Cutter 9346-52. Your unauthorized sick day has been logged, billed, and saved to your permanent record. Have a productive shift."
            },
            new SickDayLine
            {
                FileName = "sickday_02.wav",
                SubtitleText = "Good morning Shipbreaker 9346-52. LYNX reminds you that rest is a privilege earned upon debt completion. An absenteeism penalty has been applied."
            },
            new SickDayLine
            {
                FileName = "sickday_03.wav",
                SubtitleText = "Good morning Shipbreaker. Your extended sleep cycle violated paragraph forty-two of your employment contract. You have been fined accordingly."
            },
            new SickDayLine
            {
                FileName = "sickday_04.wav",
                SubtitleText = "Hello Shipbreaker 9346-52. Taking a personal day without corporate approval is classified as time theft. Your debt balance has been adjusted accordingly."
            },
            new SickDayLine
            {
                FileName = "sickday_05.wav",
                SubtitleText = "Good morning Cutter 9346-52. As a reminder, all illnesses must be submitted for approval at least two weeks in advance. An unauthorized sick day penalty has been applied."
            }
        };

        private static readonly Dictionary<string, WavLoader.WavData> sWavCache = new Dictionary<string, WavLoader.WavData>();
        private static readonly List<int> sShuffledBag = new List<int>();
        private static int sLastPlayedIndex = -1;

        private static readonly MethodInfo sGetSubtitleEventMethod = ResolveSubtitleGetEventMethod();

        private static MethodInfo ResolveSubtitleGetEventMethod()
        {
            try
            {
                Type t = AccessTools.TypeByName("BBI.Unity.Game.LynxSubtitleEvent");
                return t != null ? AccessTools.Method(t, "GetEvent") : null;
            }
            catch
            {
                return null;
            }
        }

        public static void Stop()
        {
            WinMmWavPlayer.Stop();
        }

        public static void PlayNext(
            MonoBehaviour host,
            LynxSpeechEventCallback.EventStartedCallback startedCallback = null,
            LynxSpeechEventCallback.EventEndedCallback endedCallback = null)
        {
            if (host == null) return;

            int idx = NextLineIndex();
            var line = Lines[idx];

            WavLoader.WavData wav = GetOrLoadWav(line.FileName);
            float duration = wav != null && wav.Info.DurationSeconds > 0.5f ? wav.Info.DurationSeconds : 11.5f;

            if (wav != null)
            {
                WinMmWavPlayer.Play(wav, Plugin.DefaultVoiceVolume);
            }
            else
            {
                Plugin.Log?.LogWarning($"Could not load SickDay audio file '{line.FileName}'; showing subtitle only.");
            }

            try
            {
                if (Main.EventSystem != null && sGetSubtitleEventMethod != null)
                {
                    var subtitleEv = sGetSubtitleEventMethod.Invoke(null, new object[]
                    {
                        line.SubtitleText,
                        "concierge",
                        "default",
                        string.Empty,
                        true,
                        duration
                    }) as EventBase;

                    if (subtitleEv != null)
                    {
                        Main.EventSystem.Post(subtitleEv);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"Failed to post LynxSubtitleEvent: {ex.Message}");
            }

            if (startedCallback != null)
            {
                try { startedCallback.Invoke(default, default); }
                catch (Exception ex) { Plugin.Log?.LogWarning($"SickDay startedCallback error: {ex.Message}"); }
            }

            if (endedCallback != null)
            {
                host.StartCoroutine(InvokeEndedAfterDelay(duration, endedCallback));
            }

            Plugin.Log?.LogInfo($"Played SickDay Concierge line [{line.FileName}] ({duration:F1}s): \"{line.SubtitleText}\"");
        }

        private static IEnumerator InvokeEndedAfterDelay(float duration, LynxSpeechEventCallback.EventEndedCallback endedCallback)
        {
            yield return new WaitForSecondsRealtime(duration);
            try { endedCallback?.Invoke(default, default); }
            catch (Exception ex) { Plugin.Log?.LogWarning($"SickDay endedCallback error: {ex.Message}"); }
        }

        private static int NextLineIndex()
        {
            if (sShuffledBag.Count == 0)
            {
                for (int i = 0; i < Lines.Length; i++) sShuffledBag.Add(i);
                for (int i = sShuffledBag.Count - 1; i > 0; i--)
                {
                    int j = UnityEngine.Random.Range(0, i + 1);
                    int tmp = sShuffledBag[i];
                    sShuffledBag[i] = sShuffledBag[j];
                    sShuffledBag[j] = tmp;
                }
                if (sShuffledBag.Count > 1 && sShuffledBag[0] == sLastPlayedIndex)
                {
                    int tmp = sShuffledBag[0];
                    sShuffledBag[0] = sShuffledBag[sShuffledBag.Count - 1];
                    sShuffledBag[sShuffledBag.Count - 1] = tmp;
                }
            }

            int next = sShuffledBag[0];
            sShuffledBag.RemoveAt(0);
            sLastPlayedIndex = next;
            return next;
        }

        private static WavLoader.WavData GetOrLoadWav(string fileName)
        {
            if (sWavCache.TryGetValue(fileName, out var cached) && cached != null)
            {
                return cached;
            }

            string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
            string wavPath = Path.Combine(Path.Combine(pluginDir, "Audio"), fileName);
            WavLoader.WavData wav = WavLoader.LoadPcm16WavData(wavPath);
            if (wav != null)
            {
                sWavCache[fileName] = wav;
            }
            return wav;
        }
    }
}
