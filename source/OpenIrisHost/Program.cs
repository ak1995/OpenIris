//-----------------------------------------------------------------------
// <copyright file="Program.cs">
//     Copyright (c) 2026 Jorge Otero-Millan, University of California, Berkeley.
//     Licensed under the GNU Affero General Public License v3.0. See LICENSE in the repository root.
// </copyright>
//-----------------------------------------------------------------------
namespace OpenIris.Host
{
#nullable enable

    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Runs the eye tracker without a window: the browser (web client and API) controls it, as it
    /// controls OpenIris.exe. For computers without Windows Forms.
    /// </summary>
    internal static class Program
    {
        private const string Usage = @"Runs OpenIris without a window, controlled from the browser.

OpenIrisHost [options]

  --profile NAME   Settings profile. Default: the one used last.
  --no-start       Don't start tracking: start it from the browser.
  --verbose        Show the log.

The web client is at http://localhost:PORT/ (PORT is the ServiceListeningPort setting + 1, 9001 by default).
Ctrl+C (or SIGTERM) stops tracking, finishes any recording and exits; a second one quits at once.
Exit code 0 after a clean stop, 1 for wrong arguments, 2 if OpenIris failed to start or tracking failed,
130 after quitting at once.";

        private static int Main(string[] args)
        {
            string? profile = null;
            bool start = true, verbose = false;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--help": case "-h": Console.WriteLine(Usage); return 0;
                    case "--profile":
                        if (i + 1 >= args.Length)
                        {
                            Console.Error.WriteLine("ERROR: --profile needs a value, the name of a settings profile.");
                            return 1;
                        }

                        profile = args[++i];
                        break;
                    case "--no-start": start = false; break;
                    case "--verbose": verbose = true; break;
                    default:
                        Console.Error.WriteLine($"ERROR: unknown option {args[i]}.");
                        Console.Error.WriteLine("Run OpenIrisHost --help for the options.");
                        return 1;
                }
            }

            if (verbose) Trace.Listeners.Add(new ConsoleTraceListener());

            // The settings, profiles and sample videos are in the OpenIris folder, as for OpenIris.exe.
            Directory.SetCurrentDirectory(OpenIrisFolders.Program);

            // The first Ctrl+C (or SIGTERM) stops cleanly; a second one quits at once, in case stopping
            // hangs. Not disposed: the handlers can still run while Main returns.
            var stop = new CancellationTokenSource();
            int signals = 0;
            bool StopCleanly()
            {
                if (Interlocked.Increment(ref signals) > 1)
                {
                    // Not the default handling of the signal: for SIGTERM that waits for Main too.
                    Console.Error.WriteLine("Quitting without finishing.");
                    Environment.Exit(130);
                }

                stop.Cancel();
                return true;
            }

            Console.CancelKeyPress += (_, e) => e.Cancel = StopCleanly();
#if !NETFRAMEWORK
            using var sigterm = System.Runtime.InteropServices.PosixSignalRegistration.Create(
                System.Runtime.InteropServices.PosixSignal.SIGTERM, c => c.Cancel = StopCleanly());
#endif

            // The eye tracker lives on one thread, as on the window's thread in OpenIris.exe: the web
            // server runs the browser's commands there (EyeTrackerWebServer.OnUiThread), one at a time.
            using var context = new SingleThreadSynchronizationContext();
            return context.Run(() => RunAsync(profile, start, stop.Token));
        }

        private static async Task<int> RunAsync(string? profile, bool start, CancellationToken stop)
        {
            EyeTracker eyeTracker;
            try
            {
                eyeTracker = EyeTracker.Create(profile, startRemoteServices: true);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ERROR starting OpenIris: " + ex.Message);
                return 2;
            }

            var settings = eyeTracker.Settings;
            if (profile != null && !string.Equals(settings.Profile, profile, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"ERROR: there is no settings profile '{profile}'. The profiles: {string.Join(", ", settings.Profiles)}.");
                eyeTracker.Dispose();
                return 1;
            }

            Console.WriteLine($"OpenIris: profile '{settings.Profile}' ({settings.EyeTrackerSystem}, {settings.EyeTrackingPipeline}).");
            Console.WriteLine($"Web client: http://localhost:{settings.ServiceListeningPort + 1}/  (Ctrl+C to stop)");
            Console.WriteLine($"Data folder: {Path.GetFullPath(settings.DataFolder)}");

            int exitCode = 0;
            Task? tracking = null;
            if (start)
            {
                tracking = eyeTracker.StartTracking();
            }

            // Until Ctrl+C. Tracking started from the browser shows up as a new session; report how each ends.
            var stopped = new TaskCompletionSource<bool>();
            using (stop.Register(() => stopped.TrySetResult(true)))
            {
                while (!stopped.Task.IsCompleted)
                {
                    if (tracking != null && tracking.IsCompleted)
                    {
                        exitCode = Report(tracking) ? exitCode : 2;
                        tracking = null;
                        if (exitCode != 0) break;
                    }

                    await Task.WhenAny(stopped.Task, Task.Delay(500));
                }
            }

            Console.WriteLine("Stopping... (Ctrl+C again to quit at once)");
            try
            {
                // Stops recording too, after the last frame grabbed, and waits for the files to be written.
                eyeTracker.StopTracking();

                // Tracking (started here or from the browser) ends when its task has finished writing
                // the recording: NotStarted. Wait here, so this thread keeps running its continuations.
                var timeout = Stopwatch.StartNew();
                while (!eyeTracker.NotStarted || (tracking != null && !tracking.IsCompleted))
                {
                    if (timeout.Elapsed > TimeSpan.FromSeconds(30))
                    {
                        Console.Error.WriteLine("ERROR: tracking didn't stop within 30 s.");
                        exitCode = 2;
                        break;
                    }

                    await Task.Delay(50);
                }

                if (tracking != null && tracking.IsCompleted && !Report(tracking)) exitCode = 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ERROR stopping: " + ex.Message);
                exitCode = 2;
            }
            finally
            {
                eyeTracker.Dispose();
            }

            if (settings.LastRecordedFile is string last && last.Length > 0) Console.WriteLine("Last data file: " + last);
            Console.WriteLine("Stopped.");
            return exitCode;
        }

        /// <summary>
        /// Writes how tracking ended. True if it ended without errors.
        /// </summary>
        private static bool Report(Task tracking)
        {
            if (tracking.IsFaulted)
            {
                var ex = tracking.Exception!.InnerException ?? tracking.Exception;
                Console.Error.WriteLine("ERROR tracking: " + ex.Message);
                Trace.WriteLine("ERROR tracking: " + ex);
                return false;
            }

            Console.WriteLine("Tracking stopped.");
            return true;
        }
    }

    /// <summary>
    /// Runs everything posted to it on one thread, in order, like a window's message loop.
    /// </summary>
    internal sealed class SingleThreadSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback callback, object? state, ManualResetEventSlim? done)> queue =
            new System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?, ManualResetEventSlim?)>();

        // Adding and completing under one lock, so nothing is added once the loop has ended.
        private readonly object gate = new object();
        private bool completed;
        private int threadId;

        /// <summary>
        /// Runs the callback on this context's thread. After the loop has ended (a continuation that
        /// finishes during or after shutdown), on the thread pool instead of throwing.
        /// </summary>
        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (gate)
            {
                if (!completed)
                {
                    queue.Add((d, state, null));
                    return;
                }
            }

            ThreadPool.QueueUserWorkItem(_ => Invoke(d, state));
        }

        /// <summary>
        /// Runs the callback on this context's thread and waits for it. After the loop has ended (a web
        /// request during shutdown), on the calling thread instead of throwing.
        /// </summary>
        public override void Send(SendOrPostCallback d, object? state)
        {
            if (Environment.CurrentManagedThreadId == threadId)
            {
                d(state);
                return;
            }

            using var done = new ManualResetEventSlim();
            lock (gate)
            {
                if (completed)
                {
                    d(state);
                    return;
                }

                queue.Add((d, state, done));
            }

            done.Wait();
        }

        public override SynchronizationContext CreateCopy() => this;

        /// <summary>
        /// Runs the function and everything it posts on this thread until its task finishes.
        /// </summary>
        public int Run(Func<Task<int>> main)
        {
            threadId = Environment.CurrentManagedThreadId;
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                var task = main();
                task.ContinueWith(_ => Complete(), TaskScheduler.Default);
                foreach (var (callback, state, done) in queue.GetConsumingEnumerable())
                {
                    try
                    {
                        Invoke(callback, state);
                    }
                    finally
                    {
                        done?.Set();
                    }
                }

                return task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        /// <summary>
        /// Ends the loop once what was already added has run. The queue itself isn't disposed: other
        /// threads may still post (they then run on the thread pool).
        /// </summary>
        public void Dispose() => Complete();

        private void Complete()
        {
            lock (gate)
            {
                if (completed) return;
                completed = true;
                queue.CompleteAdding();
            }
        }

        private static void Invoke(SendOrPostCallback callback, object? state)
        {
            try
            {
                callback(state);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ERROR: " + ex);
            }
        }
    }
}
