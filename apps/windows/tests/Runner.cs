using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Conflictz.Tests
{
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestAttribute : Attribute { }

    public static class Check
    {
        public static void True(bool condition, string message) { if (!condition) throw new Exception(message); }
        public static void Equal<T>(T expected, T actual, string message = "")
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{message} expected <{expected}> got <{actual}>");
        }
        public static void Lines(IEnumerable<string> expected, IEnumerable<string> actual, string message = "") =>
            Equal(string.Join("|", expected), string.Join("|", actual), message);
    }

    /// <summary>
    /// Runs every [Test] method, spread over a few processes because WPF wants one
    /// window thread each. No framework, so the build needs nothing but Windows.
    /// </summary>
    static class Runner
    {
        const int Processes = 6;
        /// <summary>Shared CI machines are several times slower.</summary>
        static readonly int TimeoutSeconds = Environment.GetEnvironmentVariable("CI") == null ? 20 : 120;
        public static string Fixtures;

        [STAThread]
        static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Fixtures = args[0];
            string filter = args.Length > 1 ? args[1] : "";
            var tests = Assembly.GetExecutingAssembly().GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(m => m.GetCustomAttribute<TestAttribute>() != null && (m.DeclaringType.Name + "." + m.Name).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(m => m.DeclaringType.Name, StringComparer.Ordinal).ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
            return args.Length > 2 ? RunShare(tests.Where((t, i) => i % Processes == int.Parse(args[2]))) : RunAll(tests.Count, args[0], filter);
        }

        static int RunAll(int count, string fixtures, string filter)
        {
            var watch = Stopwatch.StartNew();
            var results = Enumerable.Range(0, Math.Min(Processes, count)).Select(share => Task.Run(() =>
            {
                var info = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, $"\"{fixtures}\" \"{filter}\" {share}")
                { UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
                using (var process = Process.Start(info))
                {
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    lock (Fixtures) Console.Write(output);
                    return process.ExitCode;
                }
            })).ToArray();
            Task.WaitAll(results);
            int failed = results.Sum(r => r.Result < 0 ? 1 : r.Result);
            Console.WriteLine($"{count - failed} of {count} tests passed in {watch.Elapsed.TotalSeconds:0.0}s");
            return failed == 0 && count > 0 ? 0 : 1;
        }

        static void Report(string kind, string name, string detail)
        {
            Console.WriteLine($"{kind}  {name}\n      {detail}");
            // On GitHub the same text also shows on the pull request, without opening the log.
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != null)
                Console.WriteLine($"::error title={kind} {name}::{detail.Replace("%", "%25").Replace("\r", "").Replace("\n", "%0A")}");
        }

        /// <summary>Exit code is the number of failures.</summary>
        static int RunShare(IEnumerable<MethodInfo> tests)
        {
            int failed = 0;
            foreach (var test in tests.ToList())
            {
                string name = test.DeclaringType.Name + "." + test.Name;
                var one = Stopwatch.StartNew();
                using (new Timer(_ => { Report("HUNG", name, $"over {TimeoutSeconds}s"); Environment.Exit(failed + 1); }, null, TimeoutSeconds * 1000, Timeout.Infinite))
                    try
                    {
                        test.Invoke(null, null);
                        if (one.ElapsedMilliseconds > 3000) Console.WriteLine($"slow  {name} {one.ElapsedMilliseconds / 1000.0:0.0}s");
                    }
                    catch (TargetInvocationException e)
                    {
                        failed++;
                        Report("FAIL", name, e.InnerException.ToString());
                    }
            }
            return failed;
        }
    }
}
