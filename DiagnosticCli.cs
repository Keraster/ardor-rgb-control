using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ArdorRgbControl {
 internal static class DiagnosticCli {
  internal static int Run(string[] args) {
   if (args.Length < 2) return 2;
   try {
    if (args[1] == "list" && (args.Length == 2 || args.Length == 3 && args[2] == "--json")) {
     var target = DiagnosticInventory.Find(null);
     if (args.Length == 3) Console.WriteLine(DiagnosticData.Serialize(DiagnosticData.Obj(
      "target", target.Token, "label", target.Label, "status", "unique", "pnpId", "SKG2728")));
     else Console.WriteLine(target.Token + "  " + target.Label);
     return 0;
    }
    if (args[1] == "snapshot") return Snapshot(args);
    if (args[1] == "diff") return Diff(args);
    if (args[1] == "series") return Series(args);
    return 2;
   } catch (ArgumentException e) { Console.Error.WriteLine(e.Message); return 2; }
   catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
  }
  static int Snapshot(string[] args) {
   string token = null, mode = null, path = null, caseId = null, phase = "single", observation = null; bool confirm = false;
   for (int i = 2; i < args.Length; ++i) {
    if (args[i] == "--target" && i + 1 < args.Length) token = args[++i];
    else if (args[i] == "--plan" && i + 1 < args.Length) mode = args[++i];
    else if (args[i] == "--out" && i + 1 < args.Length) path = args[++i];
    else if (args[i] == "--case-id" && i + 1 < args.Length) caseId = args[++i];
    else if (args[i] == "--phase" && i + 1 < args.Length) phase = args[++i];
    else if (args[i] == "--observation" && i + 1 < args.Length) observation = args[++i];
    else if (args[i] == "--confirm-expanded") confirm = true;
    else throw new ArgumentException("Неизвестный параметр диагностики: " + args[i]);
   }
   if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(path) || (mode != "quick" && mode != "expanded") ||
    mode == "expanded" && !confirm) throw new ArgumentException("Укажите --target, --plan quick|expanded, --out; для expanded — --confirm-expanded.");
   if (!(new[] { "single", "A0", "A1", "B0", "B1", "A2", "A3" }).Contains(phase) ||
    caseId != null && (caseId.Length == 0 || caseId.Length > 80 || !System.Text.RegularExpressions.Regex.IsMatch(caseId, @"^[A-Za-z0-9][A-Za-z0-9._-]*$")) ||
    observation != null && observation.Length > 1000)
    throw new ArgumentException("Неверные --phase или --case-id.");
   DiagnosticInventory.Find(token);
   string temporary = Path.Combine(Path.GetTempPath(), "ardor-diagnostic-" + Guid.NewGuid().ToString("N") + ".json");
   try {
    using (Process worker = DiagnosticRunner.Launch(token, mode, temporary)) {
     int budget = mode == "quick" ? 33000 : 93000;
     DateTime started = DateTime.UtcNow, progress = started, lastWrite = DateTime.MinValue;
     while (!worker.WaitForExit(250)) {
      if (File.Exists(temporary)) { DateTime write = File.GetLastWriteTimeUtc(temporary);
       if (write != lastWrite) { lastWrite = write; progress = DateTime.UtcNow; } }
      if ((DateTime.UtcNow - started).TotalMilliseconds <= (lastWrite == DateTime.MinValue ? 22000 : budget) &&
       (lastWrite == DateTime.MinValue || (DateTime.UtcNow - progress).TotalMilliseconds <= 3500)) continue;
      worker.Kill(); worker.WaitForExit(1000);
      if (File.Exists(temporary)) DiagnosticRunner.FinishStopped(temporary, "native-timeout");
      break;
     }
     if (!File.Exists(temporary)) throw new IOException("Рабочий процесс не создал снимок; проверьте связь и однозначность привязки.");
    }
    var snapshot = DiagnosticData.Load(temporary);
    ((Dictionary<string, object>)snapshot["experiment"])["caseId"] = caseId;
    ((Dictionary<string, object>)snapshot["experiment"])["phase"] = phase;
    ((Dictionary<string, object>)snapshot["experiment"])["observation"] = observation;
    DiagnosticData.Save(path, snapshot);
    Console.WriteLine("Снимок: " + path + " (" + snapshot["completion"] + ")");
    return (string)snapshot["completion"] == "complete" ? 0 : 3;
   } finally { if (File.Exists(temporary)) File.Delete(temporary);
    if (File.Exists(temporary + ".caps")) File.Delete(temporary + ".caps"); }
  }
  static int Diff(string[] args) {
   if (args.Length < 4 || args.Length > 6) throw new ArgumentException("Использование: --diag diff A.json B.json [--allow-context-change] [--json]");
   bool observation = false, json = false;
   for (int i = 4; i < args.Length; ++i) {
    if (args[i] == "--allow-context-change") observation = true;
    else if (args[i] == "--json") json = true;
    else throw new ArgumentException("Неизвестный параметр: " + args[i]);
   }
   string result = DiagnosticDiff.Compare(DiagnosticData.Load(args[2]), DiagnosticData.Load(args[3]), observation);
   Console.WriteLine(json ? DiagnosticData.Serialize(DiagnosticData.Obj("observationOnly", observation, "report", result)) : result);
   return 0;
  }
  static int Series(string[] args) {
   if (args.Length != 8 && args.Length != 9) throw new ArgumentException("Использование: --diag series A0 A1 B0 B1 A2 A3 [--single-factor-confirmed]");
   bool confirmed = args.Length == 9 && args[8] == "--single-factor-confirmed";
   if (args.Length == 9 && !confirmed) throw new ArgumentException("Неизвестный параметр серии.");
   Console.WriteLine(DiagnosticSeries.Compare(args.Skip(2).Take(6).ToArray(), confirmed));
   return 0;
  }
 }
}
