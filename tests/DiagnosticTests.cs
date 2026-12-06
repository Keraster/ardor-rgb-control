using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;

namespace ArdorRgbControl {
 internal static class DiagnosticTests {
  sealed class FakeProbe : IReadProbe {
   internal readonly List<byte> Calls = new List<byte>();
   internal Func<byte, ProbeResult> Reply;
   public string Capabilities { get; set; }
   public ProbeResult Read(byte code) {
    Calls.Add(code);
    return Reply == null ? new ProbeResult { State = "ok", Type = 1, Current = code, Maximum = 100, Elapsed = 1 } : Reply(code);
   }
   public void Dispose() { }
  }
  static int count;
  static void Check(bool value, string name) {
   if (!value) throw new Exception("FAILED: " + name);
   ++count; Console.WriteLine("PASS " + name);
  }
  static Dictionary<string, object> Capture(FakeProbe probe, string mode, Func<bool> cancel) {
   return DiagnosticScanner.Capture(probe,
    new DiagnosticTarget { Device = @"\\.\DISPLAY2", DeviceId = @"MONITOR\SKG2728\TEST", Bounds = new Rectangle(0, 0, 2560, 1440) },
    mode, cancel, delegate(Dictionary<string, object> value) { });
  }
  static void Throws(Action action, string name) {
   bool did = false; try { action(); } catch { did = true; }
   Check(did, name);
  }
  [STAThread] static int Main() {
   try {
    var probe = new FakeProbe { Capabilities = MonitorConnection.ExpectedCapabilities };
    var result = Capture(probe, "quick", delegate { return false; });
    Check((string)result["completion"] == "complete", "quick completes on fake");
    Check(probe.Calls.Count == 18 && !probe.Calls.Contains(0x02) && !probe.Calls.Contains(0xD6), "reviewed quick plan and prohibited codes");
    Check((string)((Dictionary<string, object>)result["target"])["profileId"] == "legacy-skg2728-v1", "exact fingerprint profile");
    Check(!string.IsNullOrEmpty(DiagnosticEdid.Describe()), "EDID metadata reports explicit status");
    Check(DiagnosticCapabilities.Summary(MonitorConnection.ExpectedCapabilities).Contains("MCCS 2.1") &&
     !DiagnosticCapabilities.Summary(MonitorConnection.ExpectedCapabilities).Contains(" D0 "), "capabilities parser keeps legacy vendor code separate");
    var unknown = new FakeProbe { Capabilities = "unknown" };
    Capture(unknown, "quick", delegate { return false; });
    Check(unknown.Calls.Count == 5 && !unknown.Calls.Contains(0xD0), "unknown fingerprint gets narrow read plan");
    Throws(delegate { DiagnosticScanner.Plan("expanded", false); }, "unknown fingerprint cannot expand");
    int calls = 0;
    var cancelled = Capture(new FakeProbe { Capabilities = "unknown" }, "quick", delegate { return ++calls > 2; });
    Check((string)cancelled["stopReason"] == "user-cancel" && (string)cancelled["completion"] == "partial", "cancel gives partial result");
    var failing = new FakeProbe { Capabilities = "unknown", Reply = delegate(byte code) {
     return new ProbeResult { State = "io-error", Error = 123, Elapsed = 1 };
    } };
    var failed = Capture(failing, "quick", delegate { return false; });
    Check(failing.Calls.Count == 3 && (string)failed["stopReason"] == "transport-failures", "three transport failures stop reads");
    var changedTarget = new FakeProbe { Capabilities = "unknown" };
    var stopped = DiagnosticScanner.Capture(changedTarget,
     new DiagnosticTarget { Device = @"\\.\DISPLAY2", DeviceId = @"MONITOR\SKG2728\TEST", Bounds = new Rectangle(0, 0, 2560, 1440) },
     "quick", delegate { return false; }, delegate(Dictionary<string, object> value) { },
     delegate { throw new InvalidOperationException("hotplug"); });
    Check(changedTarget.Calls.Count == 0 && (string)stopped["stopReason"] == "target-changed", "hotplug stops before next GET");
    int active = 0, peak = 0;
    var jobs = new[] { Task.Run(delegate { return DdcGate.Run(delegate { int current = Interlocked.Increment(ref active);
     peak = Math.Max(peak, current); Thread.Sleep(100); Interlocked.Decrement(ref active); return 0; }); }),
     Task.Run(delegate { return DdcGate.Run(delegate { int current = Interlocked.Increment(ref active);
      peak = Math.Max(peak, current); Thread.Sleep(100); Interlocked.Decrement(ref active); return 0; }); }) };
    Task.WaitAll(jobs);
    Check(peak == 1, "DDC gate serializes concurrent callers");
    var zero = new FakeProbe { Capabilities = "unknown", Reply = delegate(byte code) {
     return new ProbeResult { State = "ok", Type = 1, Current = 0, Maximum = 100, Elapsed = 1 };
    } };
    var zeroSnap = Capture(zero, "quick", delegate { return false; });
    var first = (Dictionary<string, object>)((List<object>)zeroSnap["entries"])[0];
    Check((uint?)first["current"] == 0 && (string)first["state"] == "ok", "valid zero remains distinct from error");
    string path = Path.Combine(Path.GetTempPath(), "ardor-test-" + Guid.NewGuid().ToString("N") + ".json");
    try {
     DiagnosticData.Save(path, result);
     var loaded = DiagnosticData.Load(path);
     Check(((object[])loaded["entries"]).Length == 18, "snapshot round trip");
     var partial = Capture(new FakeProbe { Capabilities = "unknown" }, "quick", delegate { return true; });
     ((List<object>)partial["entries"]).Clear();
     DiagnosticData.Save(path, partial);
     var timedOut = DiagnosticRunner.FinishStopped(path, "native-timeout");
     var timeoutRows = (object[])timedOut["entries"];
     Check((string)((Dictionary<string, object>)timeoutRows[0])["state"] == "timeout" && timeoutRows.Length == 5,
      "stopped worker preserves timeout and unstarted codes");
     File.WriteAllText(path, "{\"schemaVersion\":1,\"schemaVersion\":1}");
     Throws(delegate { DiagnosticData.Load(path); }, "duplicate JSON key rejected");
     File.WriteAllText(path, "{\"schemaVersion\":2,\"kind\":\"vcp-snapshot\",\"entries\":[]}");
     Throws(delegate { DiagnosticData.Load(path); }, "unknown schema rejected");
     File.WriteAllText(path, new string('x', 2 * 1024 * 1024 + 1));
     Throws(delegate { DiagnosticData.Load(path); }, "oversized import rejected");
    } finally { if (File.Exists(path)) File.Delete(path); }
    var a = Capture(new FakeProbe { Capabilities = "unknown" }, "quick", delegate { return false; });
    var b = Capture(new FakeProbe { Capabilities = "unknown", Reply = delegate(byte code) {
     return new ProbeResult { State = "ok", Type = 1, Current = (uint)(code == 0x10 ? 99 : code), Maximum = 100, Elapsed = 1 };
    } }, "quick", delegate { return false; });
    // Both captures are from the same fake target, but capture IDs must differ.
    Check(DiagnosticDiff.Compare(a, b, false).Contains("0x10"), "offline diff sees changed value");
    ((Dictionary<string, object>)b["target"])["unitKey"] = "different";
    Throws(delegate { DiagnosticDiff.Compare(a, b, false); }, "cross-device diff rejected");
    string[] phases = { "A0", "A1", "B0", "B1", "A2", "A3" };
    var files = new string[6];
    try {
     for (int i = 0; i < 6; ++i) {
      bool changed = i == 2 || i == 3;
      var snap = Capture(new FakeProbe { Capabilities = "unknown", Reply = delegate(byte code) {
       return new ProbeResult { State = "ok", Type = 1,
        Current = (uint)(changed && code == 0x10 ? 80 : code), Maximum = 100, Elapsed = 1 };
      } }, "quick", delegate { return false; });
      var experiment = (Dictionary<string, object>)snap["experiment"];
      experiment["caseId"] = "P-01"; experiment["phase"] = phases[i];
      files[i] = Path.Combine(Path.GetTempPath(), "ardor-series-" + Guid.NewGuid().ToString("N") + ".json");
      DiagnosticData.Save(files[i], snap);
     }
     Check(DiagnosticSeries.Compare(files, true).Contains("обратимая корреляция"), "six phase reversible correlation stays a candidate");
     Check(!DiagnosticSeries.Compare(files, false).Contains("обратимая корреляция"), "single factor declaration required");
    } finally { foreach (string file in files) if (file != null && File.Exists(file)) File.Delete(file); }
    using (var form = new MonitorCenterForm()) {
     var tabs = form.Controls.OfType<TabControl>().Single();
     Check(tabs.TabPages.Count == 1 && tabs.TabPages[0].Text == "Диагностика", "diagnostic panel constructs without device access");
    }
    Console.WriteLine("TOTAL " + count); return 0;
   } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
  }
 }
}
