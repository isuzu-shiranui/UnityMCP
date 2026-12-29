using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using UnityEditor;
using UnityEditor.Compilation;

using UnityEngine;

using UnityMCP.Editor.Core;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Measures the same frames several times over and saves each lap, so that a later measurement
    /// can be compared with the spread between laps instead of with a single number.
    /// </summary>
    internal static class LapMeasurement
    {
        /// <summary>The Profiler keeps 300 frames by default, and a lap is read once it is over.</summary>
        public const int MaxFrames = 300;

        public const int MaxLaps = 20;

        public const int MaxWarmupLaps = 20;

        public const int MaxSettleFrames = 3600;

        private const double MaxLagSeconds = 5;
        private const int ShownMarkers = 10;
        private const int ShownErrors = 5;

        /// <summary>The steps of a measurement. The last one carries the reply.</summary>
        /// <param name="step">Called before each frame with its number within the lap; may be null.</param>
        /// <param name="deltaTime">Seconds each frame advances the game by, or 0 to leave time alone.</param>
        /// <param name="beginLap">Called with the number of each lap before its settling frames; may be null.</param>
        /// <param name="settleFrames">Frames to run before each lap without measuring them.</param>
        /// <param name="warmupLaps">Laps to run first without measuring them, numbered from below zero.</param>
        /// <param name="aside">The marker to report the frames without.</param>
        public static IEnumerator<FrameStep> Run(
            string fullPath, int frames, int laps, Action<int> step, float deltaTime, Action<int> beginLap, int settleFrames,
            int warmupLaps = 0, string aside = MarkerRanking.FileClosing)
        {
            var measured = new List<MarkerRanking.Lap>(laps);
            var savedDelta = Time.captureDeltaTime;
            using var pace = new GpuPace();

            try
            {
                if (deltaTime > 0)
                {
                    Time.captureDeltaTime = deltaTime;
                }

                for (var lap = -warmupLaps; lap < laps; lap++)
                {
                    beginLap?.Invoke(lap);
                    step?.Invoke(0);

                    for (var i = 0; i < settleFrames; i++)
                    {
                        pace.Next();

                        foreach (var wait in NextFrame())
                        {
                            yield return wait;
                        }
                    }

                    // Reading the computer takes time, so it is kept out of the recorded frames.
                    var host = new HostLoad();
                    using var errors = new LoggedErrors();
                    using var ranking = lap < 0 ? null : new MarkerRanking(frames, aside);

                    // The Profiler records from the frame after the one it is turned on in.
                    pace.Next();

                    foreach (var wait in NextFrame())
                    {
                        yield return wait;
                    }

                    var steps = new List<long>(frames);

                    for (var i = 0; i < frames; i++)
                    {
                        pace.Next();
                        steps.Add(GpuPace.Now());
                        step?.Invoke(i);

                        foreach (var wait in NextFrame())
                        {
                            yield return wait;
                        }
                    }

                    if (ranking == null)
                    {
                        continue;
                    }

                    var givesUpAt = EditorApplication.timeSinceStartup + MaxLagSeconds;

                    while (ranking.Recorded < frames && EditorApplication.timeSinceStartup < givesUpAt)
                    {
                        yield return FrameStep.Wait();
                    }

                    var otherCores = host.OtherCores();
                    var gpuMemory = host.GpuMemory();
                    var referenceMs = HostLoad.ReferenceMs();
                    var read = ranking.ReadLap(pace.Waits);
                    read.Steps = steps;
                    read.Errors = errors.Count;
                    read.ErrorMessages = errors.Messages;
                    read.OtherCores = otherCores;
                    read.GpuMemory = gpuMemory;
                    read.ReferenceMs = referenceMs;
                    measured.Add(read);
                }
            }
            finally
            {
                if (deltaTime > 0)
                {
                    Time.captureDeltaTime = savedDelta;
                }
            }

            var report = Report(measured, frames);
            report["warmupLaps"] = warmupLaps;
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, report.ToString(Formatting.None));
            yield return FrameStep.Done(Summary(report, fullPath));
        }

        /// <summary>What is saved: every marker, with one value per lap.</summary>
        internal static JObject Report(IReadOnlyList<MarkerRanking.Lap> laps, int frames)
        {
            var markers = new JObject();

            foreach (var name in laps.SelectMany(lap => lap.Markers.Keys).Distinct().OrderBy(name => name, StringComparer.Ordinal))
            {
                var perLap = laps.Select(lap => lap.Markers.TryGetValue(name, out var cost) ? cost : default).ToArray();
                var row = new JObject { ["selfMs"] = new JArray(perLap.Select(cost => (object)Math.Round(cost.SelfMs, 4)).ToArray()) };

                // The GPU reports one time per marker, with no children to tell apart and no calls.
                if (!name.StartsWith(MarkerRanking.GpuPrefix, StringComparison.Ordinal))
                {
                    row["totalMs"] = new JArray(perLap.Select(cost => (object)Math.Round(cost.TotalMs, 4)).ToArray());
                    row["calls"] = new JArray(perLap.Select(cost => (object)Math.Round(cost.Calls, 2)).ToArray());
                }

                markers[name] = row;
            }

            var report = new JObject
            {
                ["frames"] = frames,
                ["recordedFrames"] = new JArray(laps.Select(lap => (object)lap.FrameMs.Count).ToArray()),
                ["laps"] = laps.Count,
                ["playing"] = EditorApplication.isPlaying,
                ["codeOptimization"] = CompilationPipeline.codeOptimization.ToString().ToLowerInvariant(),
                ["renderingThreading"] = SystemInfo.renderingThreadingMode.ToString(),
                ["unity"] = Application.unityVersion,
                ["editorStarted"] = EditorStarted(),
                ["project"] = Path.GetDirectoryName(Application.dataPath)!.Replace('\\', '/'),
                ["packages"] = Packages(),
                ["frameMs"] = FrameTimes(laps.Select(lap => (IReadOnlyCollection<double>)lap.FrameMs).ToList()),
            };

            var host = new JObject { ["referenceMs"] = new JArray(laps.Select(lap => (object)Math.Round(lap.ReferenceMs, 3)).ToArray()) };

            if (laps.All(lap => lap.OtherCores.HasValue))
            {
                host["otherCores"] = new JArray(laps.Select(lap => (object)Math.Round(lap.OtherCores.Value, 2)).ToArray());
            }

            if (laps.All(lap => lap.GpuMemory.HasValue))
            {
                host["gpuMemoryMB"] = new JArray(laps.Select(lap => (object)Math.Round(lap.GpuMemory.Value.UsedMB)).ToArray());
                host["gpuMemoryBudgetMB"] = new JArray(laps.Select(lap => (object)Math.Round(lap.GpuMemory.Value.BudgetMB)).ToArray());
                host["gpuMemoryAllMB"] = new JArray(laps.Select(lap => (object)Math.Round(lap.GpuMemory.Value.AllMB)).ToArray());
                host["gpuMemorySizeMB"] = new JArray(laps.Select(lap => (object)Math.Round(lap.GpuMemory.Value.SizeMB)).ToArray());
            }

            report["host"] = host;
            report["loggedErrors"] = new JArray(laps.Select(lap => (object)lap.Errors).ToArray());

            if (laps.Any(lap => lap.Errors > 0))
            {
                report["errorMessages"] = new JArray(laps.SelectMany(lap => lap.ErrorMessages)
                    .GroupBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(group => (Message: group.Key, Count: group.Sum(pair => pair.Value)))
                    .OrderByDescending(error => error.Count)
                    .Take(ShownErrors)
                    .Select(error => (object)new JObject { ["message"] = error.Message, ["count"] = error.Count })
                    .ToArray());
            }

            if (laps.All(lap => lap.AsideMs != null))
            {
                report["frameMsWithoutFileClosing"] = FrameTimes(laps
                    .Select(lap => (IReadOnlyCollection<double>)lap.FrameMs.Select((ms, i) => Math.Max(0, ms - lap.AsideMs[i])).ToList())
                    .ToList());
            }

            if (laps.All(lap => lap.MainThread != null))
            {
                var mainThread = new JObject();

                foreach (var part in MainThreadTime.Parts)
                {
                    mainThread[part] = PerLap(laps.Select(lap => (IReadOnlyCollection<double>)lap.MainThread.Frames[part]), 0.5);
                }

                report["mainThread"] = mainThread;
                report["waits"] = laps[laps.Count - 1].MainThread.Places();
                report["worstFrames"] = new JArray(laps.Select(lap => (object)lap.MainThread.Worst(lap.Steps)).ToArray());
            }

            report["markers"] = markers;
            return report;
        }

        /// <summary>The version of each package, or the folder or commit it comes from.</summary>
        private static JObject Packages()
        {
            var packages = new JObject();

            foreach (var package in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()
                .OrderBy(package => package.name, StringComparer.Ordinal))
            {
                var version = package.packageId.Substring(package.packageId.IndexOf('@') + 1);
                packages[package.name] = package.git?.hash is { Length: > 0 } hash ? $"{version} ({hash})" : version;
            }

            return packages;
        }

        /// <summary>Tells two measurements of one Editor from two that each had an Editor of their own.</summary>
        private static string EditorStarted()
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            return process.StartTime.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        private static JObject Summary(JObject report, string fullPath)
        {
            var summary = new JObject { ["saved"] = fullPath.Replace('\\', '/') };

            foreach (var property in report.Properties().Where(property => property.Name is not ("markers" or "packages")))
            {
                summary[property.Name] = property.Value;
            }

            summary["costliest"] = new JArray(((JObject)report["markers"]).Properties()
                .Select(marker => (marker.Name, SelfMs: Median(marker.Value["selfMs"]!.Select(value => (double)value))))
                .OrderByDescending(marker => marker.SelfMs)
                .Take(ShownMarkers)
                .Select(marker => (object)new JObject { ["marker"] = marker.Name, ["selfMs"] = Math.Round(marker.SelfMs, 3) })
                .ToArray());

            var notes = new JArray();

            if (FrameProfiler.OptimizationNote(CompilationPipeline.codeOptimization) is { } optimization)
            {
                notes.Add(optimization);
            }

            if (FrameProfiler.RenderThreadNote(Application.isBatchMode, SystemInfo.renderingThreadingMode) is { } rendering)
            {
                notes.Add(rendering);
            }

            if (report["recordedFrames"]!.Any(recorded => (int)recorded < (int)report["frames"]))
            {
                notes.Add("The Profiler recorded fewer frames than were run; see 'recordedFrames'.");
            }

            if (report["errorMessages"] != null)
            {
                notes.Add("Errors were logged during the laps; see 'errorMessages'. Code that throws leaves out the rest of its work, so the frames can look faster than they are.");
            }

            if (notes.Count > 0)
            {
                summary["notes"] = notes;
            }

            return summary;
        }

        /// <summary>Waits for the next frame of the game, or of the Editor outside play mode.</summary>
        internal static IEnumerable<FrameStep> NextFrame()
        {
            var before = Time.frameCount;

            do
            {
                if (!EditorApplication.isPlaying)
                {
                    EditorApplication.QueuePlayerLoopUpdate();
                }

                yield return FrameStep.Wait();
            }
            while (EditorApplication.isPlaying && Time.frameCount == before);
        }

        private static JObject FrameTimes(IReadOnlyCollection<IReadOnlyCollection<double>> laps) => new()
        {
            ["median"] = PerLap(laps, 0.5),
            ["p95"] = PerLap(laps, 0.95),
            ["worst"] = PerLap(laps, 1),
        };

        private static JArray PerLap(IEnumerable<IReadOnlyCollection<double>> laps, double share) =>
            new(laps.Select(lap => (object)Math.Round(Percentile(lap, share), 3)).ToArray());

        private static double Median(IEnumerable<double> values) => Percentile(values.ToList(), 0.5);

        /// <summary>The smallest value that at least this share of the values does not exceed.</summary>
        internal static double Percentile(IReadOnlyCollection<double> values, double share)
        {
            if (values.Count == 0)
            {
                return 0;
            }

            var sorted = values.OrderBy(value => value).ToList();
            return sorted[Math.Max(0, (int)Math.Ceiling(share * sorted.Count) - 1)];
        }
    }
}
