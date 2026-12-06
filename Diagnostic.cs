using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ArdorRgbControl {
 internal static class DdcGate {
  internal static T Run<T>(Func<T> action) {
   using (var mutex = new Mutex(false, @"Local\ArdorRgbControl.Ddc")) {
    bool entered = false;
    try {
     try { entered = mutex.WaitOne(3000); } catch (AbandonedMutexException) { entered = true; }
     if (!entered) throw new TimeoutException("Монитор занят другим сеансом приложения.");
     return action();
    } finally { if (entered) mutex.ReleaseMutex(); }
   }
  }
 }

 internal sealed class DiagnosticTarget {
  internal IntPtr LogicalHandle;
  internal string Device;
  internal string DeviceId;
  internal Rectangle Bounds;
  internal string Token { get { return DiagnosticData.Hash(Device + "|" + DeviceId).Substring(0, 20); } }
  internal string Label { get { return "AQ27H1 (SKG2728) · " + Device + " · " + Bounds.Width + "x" + Bounds.Height; } }
 }

 internal static class DiagnosticInventory {
  internal static DiagnosticTarget Find(string token) {
   var found = new List<DiagnosticTarget>();
   Exception failure = null;
   Native.EnumMonitorProc callback = delegate(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data) {
    try {
     var info = new Native.MonitorInfo(); info.Size = (uint)Marshal.SizeOf(typeof(Native.MonitorInfo));
     if (!Native.GetMonitorInfo(monitor, ref info)) throw Native.LastError();
     for (uint i = 0; i < 16; ++i) {
      var device = new Native.DisplayDevice(); device.Size = (uint)Marshal.SizeOf(typeof(Native.DisplayDevice));
      if (!Native.EnumDisplayDevices(info.Device, i, ref device, 0)) break;
      if (device.DeviceId != null && device.DeviceId.StartsWith(@"MONITOR\SKG2728\", StringComparison.OrdinalIgnoreCase)) {
       found.Add(new DiagnosticTarget { LogicalHandle = monitor, Device = info.Device, DeviceId = device.DeviceId,
        Bounds = Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom) });
      }
     }
     return true;
    } catch (Exception e) { failure = e; return false; }
   };
   bool ok = Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
   if (failure != null) throw failure;
   if (!ok) throw Native.LastError();
   if (found.Count != 1) throw new InvalidOperationException(found.Count == 0 ?
    "AQ27H1 (SKG2728) не найден среди активных экранов." :
    "Несколько экранов SKG2728 или зеркалирование: однозначная привязка невозможна. Расширьте рабочий стол или оставьте один AQ27H1.");
   if (token != null && token != found[0].Token) throw new InvalidOperationException("Выбранный экран изменился. Обновите список.");
   return found[0];
  }
 }

 internal static class DiagnosticEdid {
  internal static string Describe() {
   try {
    using (var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\SKG2728")) {
     if (root == null) return "EDID недоступен";
     string[] instances = root.GetSubKeyNames();
     if (instances.Length != 1) return "EDID не привязан однозначно к активному экрану";
     using (var parameters = root.OpenSubKey(instances[0] + @"\Device Parameters")) {
      byte[] raw = parameters == null ? null : parameters.GetValue("EDID") as byte[];
      if (raw == null || raw.Length < 128) return "EDID недоступен";
      byte[] header = { 0, 255, 255, 255, 255, 255, 255, 0 };
      if (!raw.Take(8).SequenceEqual(header) || raw.Take(128).Sum(x => (int)x) % 256 != 0)
       return "EDID повреждён или имеет неверную контрольную сумму";
      int vendor = raw[8] << 8 | raw[9];
      string maker = new string(new[] { (char)('A' + ((vendor >> 10 & 31) - 1)),
       (char)('A' + ((vendor >> 5 & 31) - 1)), (char)('A' + ((vendor & 31) - 1)) });
      string name = null;
      for (int offset = 54; offset <= 108; offset += 18) {
       if (raw[offset] == 0 && raw[offset + 1] == 0 && raw[offset + 3] == 0xFC)
        name = Encoding.ASCII.GetString(raw, offset + 5, 13).Trim('\0', '\n', '\r', ' ');
      }
      return "EDID " + maker + " " + (name ?? "модель " + (raw[11] << 8 | raw[10]).ToString("X4")) +
       " · " + (raw[21] * 10) + "×" + (raw[22] * 10) + " мм · " + (raw[17] + 1990);
     }
    }
   } catch { return "EDID недоступен"; }
  }
 }

 internal sealed class ProbeResult {
  internal string State;
  internal uint? Type, Current, Maximum;
  internal uint? Error;
  internal long Elapsed;
  internal string Detail;
 }

 // The scanner receives only this read interface. It cannot reach the RGB writer.
 internal interface IReadProbe : IDisposable {
  string Capabilities { get; }
  ProbeResult Read(byte code);
 }

 internal sealed class NativeReadProbe : IReadProbe {
  Native.PhysicalMonitor[] handles;
  internal NativeReadProbe(DiagnosticTarget target) {
   uint count;
   if (!Native.GetNumberOfPhysicalMonitorsFromHMONITOR(target.LogicalHandle, out count)) throw Native.LastError();
   if (count != 1) throw new InvalidOperationException("Один экран Windows соответствует нескольким физическим целям; скан остановлен.");
   var group = new Native.PhysicalMonitor[1];
   if (!Native.GetPhysicalMonitorsFromHMONITOR(target.LogicalHandle, 1, group)) throw Native.LastError();
   handles = group;
   try {
    uint length;
    if (!Native.GetCapabilitiesStringLength(group[0].Handle, out length)) throw Native.LastError();
    if (length == 0 || length > 65536) throw new InvalidOperationException("Некорректная длина capabilities.");
    var raw = new StringBuilder((int)length);
    if (!Native.CapabilitiesRequestAndCapabilitiesReply(group[0].Handle, raw, length)) throw Native.LastError();
    Capabilities = raw.ToString();
   } catch { Dispose(); throw; }
  }
  public string Capabilities { get; private set; }
  public ProbeResult Read(byte code) {
   var watch = Stopwatch.StartNew(); uint type, current, maximum;
   bool ok = Native.GetVCPFeatureAndVCPFeatureReply(handles[0].Handle, code, out type, out current, out maximum);
   uint error = ok ? 0u : unchecked((uint)Marshal.GetLastWin32Error());
   watch.Stop();
   if (!ok) return new ProbeResult { State = error == 0xC0262584 ? "unsupported" : "io-error", Error = error,
    Elapsed = watch.ElapsedMilliseconds, Detail = new Win32Exception(unchecked((int)error)).Message };
   if (type > 1) return new ProbeResult { State = "invalid-reply", Elapsed = watch.ElapsedMilliseconds, Detail = "Неизвестный nativeType: " + type };
   return new ProbeResult { State = "ok", Type = type, Current = current, Maximum = maximum, Elapsed = watch.ElapsedMilliseconds };
  }
  public void Dispose() {
   var owned = handles; handles = null;
   if (owned != null) Native.DestroyPhysicalMonitors((uint)owned.Length, owned);
  }
 }

 internal static class DiagnosticData {
  static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 32 };
  internal static string Hash(string value) {
   using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
  }
  internal static string Code(byte code) { return "0x" + code.ToString("X2", CultureInfo.InvariantCulture); }
  internal static string UnitKey() {
   string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArdorRgbControl");
   string path = Path.Combine(folder, "diagnostic-unit.key");
   Directory.CreateDirectory(folder);
   if (!File.Exists(path)) { try { using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) {
    byte[] value = Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N")); stream.Write(value, 0, value.Length);
   } } catch (IOException) { } }
   string key = File.ReadAllText(path).Trim();
   if (key.Length != 32 || !key.All(Uri.IsHexDigit)) throw new InvalidDataException("Некорректный локальный ключ диагностики.");
   return key;
  }
  internal static Dictionary<string, object> Obj(params object[] pairs) {
   var result = new Dictionary<string, object>();
   for (int i = 0; i < pairs.Length; i += 2) result.Add((string)pairs[i], pairs[i + 1]);
   return result;
  }
  internal static string Serialize(object value) { return Json.Serialize(value); }
  internal static Dictionary<string, object> Load(string path) {
   if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new InvalidDataException("Файл превышает лимит 2 МиБ.");
   string source = File.ReadAllText(path, Encoding.UTF8);
   RejectDuplicateKeys(source);
   var value = Json.DeserializeObject(source) as Dictionary<string, object>;
   if (value == null || !value.ContainsKey("schemaVersion") || Convert.ToInt32(value["schemaVersion"]) != 1 ||
    !value.ContainsKey("kind") || (string)value["kind"] != "vcp-snapshot") throw new InvalidDataException("Неизвестный формат снимка.");
   var rows = value.ContainsKey("entries") ? value["entries"] as object[] : null;
   if (rows == null || rows.Length > 256) throw new InvalidDataException("Неверное количество VCP-строк.");
   var codes = new HashSet<string>();
   foreach (object row in rows) {
    var entry = row as Dictionary<string, object>;
    if (entry == null || !entry.ContainsKey("code")) throw new InvalidDataException("Неверная VCP-строка.");
    string code = entry["code"] as string;
    if (code == null || code.Length != 4 || !code.StartsWith("0x", StringComparison.Ordinal) ||
     !code.Substring(2).All(c => "0123456789ABCDEF".Contains(c)) || !codes.Add(code)) throw new InvalidDataException("Дублирующийся или неверный VCP-код.");
   }
   return value;
  }
  internal static void RejectDuplicateKeys(string source) {
   var objects = new Stack<HashSet<string>>();
   var containers = new Stack<char>();
   for (int i = 0; i < source.Length; ++i) {
    char ch = source[i];
    if (ch == '{') { containers.Push(ch); objects.Push(new HashSet<string>()); }
    else if (ch == '[') containers.Push(ch);
    else if (ch == '}' || ch == ']') {
     if (containers.Count == 0 || containers.Pop() != (ch == '}' ? '{' : '[')) throw new InvalidDataException("Некорректный JSON.");
     if (ch == '}') objects.Pop();
    } else if (ch == '"') {
     var text = new StringBuilder(); bool closed = false;
     while (++i < source.Length) {
      ch = source[i];
      if (ch == '"') { closed = true; break; }
      if (ch == '\\') {
       if (++i >= source.Length) break;
       if (source[i] == 'u' && i + 4 < source.Length) {
        int point;
        if (int.TryParse(source.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out point)) {
         text.Append((char)point); i += 4; continue;
        }
       }
       text.Append(source[i]);
      } else text.Append(ch);
     }
     if (!closed) throw new InvalidDataException("Незавершённая строка JSON.");
     int next = i + 1; while (next < source.Length && char.IsWhiteSpace(source[next])) ++next;
     if (next < source.Length && source[next] == ':' && containers.Count > 0 && containers.Peek() == '{' &&
      !objects.Peek().Add(text.ToString())) throw new InvalidDataException("Повторяющийся ключ JSON: " + text);
    }
   }
   if (containers.Count != 0) throw new InvalidDataException("Некорректный JSON.");
  }
  internal static void Save(string path, object value) {
   string full = Path.GetFullPath(path);
   string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
   try {
    File.WriteAllText(temp, Serialize(value), new UTF8Encoding(false));
    if (File.Exists(full)) File.Replace(temp, full, null); else File.Move(temp, full);
   } finally { if (File.Exists(temp)) File.Delete(temp); }
  }
 }

 internal static class DiagnosticCapabilities {
  internal static string Summary(string raw) {
   int start = raw.IndexOf("vcp(", StringComparison.OrdinalIgnoreCase);
   if (start < 0) return "vcp(...) отсутствует или не распознано";
   var codes = new List<string>(); var token = new StringBuilder(); int depth = 1;
   for (int i = start + 4; i < raw.Length; ++i) {
    char ch = raw[i];
    if (ch == '(') { if (++depth > 16) return "Слишком глубокая строка capabilities"; Flush(token, codes); }
    else if (ch == ')') { Flush(token, codes); if (--depth == 0) {
     int version = raw.IndexOf("mccs_ver(", StringComparison.OrdinalIgnoreCase);
     string mccs = version < 0 ? "не указана" : raw.Substring(version + 9).Split(')')[0];
     return "MCCS " + mccs + " · заявлены VCP: " + string.Join(" ", codes.Distinct().ToArray()) +
      "\nПеречень не подтверждает чтение или запись каждого кода.";
    } }
    else if (depth == 1 && Uri.IsHexDigit(ch)) token.Append(ch);
    else if (depth == 1) Flush(token, codes);
   }
   return "Строка capabilities обрывается до закрывающей скобки vcp(...).";
  }
  static void Flush(StringBuilder token, List<string> codes) {
   if (token.Length == 2) codes.Add(token.ToString().ToUpperInvariant());
   token.Length = 0;
  }
 }

 internal static class DiagnosticScanner {
  static readonly byte[] QuickKnown = { 0x10,0x12,0x14,0x16,0x18,0x1A,0x60,0x62,0x72,0x86,0x87,0x8D,0xCC,0xD0,0xD1,0xD2,0xDC,0xDF };
  static readonly byte[] QuickUnknown = { 0x10,0x12,0x14,0x60,0xDF };
  static readonly byte[] ExpandedExtra = { 0x20,0x30,0x6C,0x6E,0x70 };
  internal static byte[] Plan(string mode, bool known) {
   if (mode == "quick") return known ? QuickKnown : QuickUnknown;
   if (mode == "expanded" && known) return QuickKnown.Concat(ExpandedExtra).Distinct().OrderBy(x => x).ToArray();
   throw new ArgumentException("Расширенный план доступен только для проверенного профиля.");
  }
  internal static Dictionary<string, object> Capture(IReadProbe probe, DiagnosticTarget target, string mode,
   Func<bool> cancelled, Action<Dictionary<string, object>> progress, Action validateTarget = null) {
   bool known = probe.Capabilities == MonitorConnection.ExpectedCapabilities;
   byte[] codes = Plan(mode, known);
   var entries = new List<object>();
   var targetData = DiagnosticData.Obj("unitKey", DiagnosticData.UnitKey(), "pnpId", "SKG2728",
    "profileId", known ? (object)"legacy-skg2728-v1" : null, "firmware", null,
    "capabilitiesSha256", DiagnosticData.Hash(probe.Capabilities));
   var context = DiagnosticData.Obj("topologyKey", DiagnosticData.Hash(target.Device + "|" + target.Bounds).Substring(0, 20),
    "transport", "unknown", "osdInput", null, "resolution", target.Bounds.Width + "x" + target.Bounds.Height,
    "refreshHz", null, "windowsHdr", null, "monitorHdr", null, "preset", null,
    "hostVrr", null, "monitorVrr", null, "mprt", null, "menuState", "unknown");
   var snapshot = DiagnosticData.Obj("schemaVersion", 1, "kind", "vcp-snapshot", "synthetic", false,
    "captureId", Guid.NewGuid().ToString("N"), "capturedAtUtc", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
    "target", targetData, "context", context,
    "experiment", DiagnosticData.Obj("caseId", null, "phase", "single", "observation", null),
    "plan", DiagnosticData.Obj("id", mode + "-v1", "mode", mode,
     "codes", codes.Select(DiagnosticData.Code).ToArray(), "confirmedContinuousCodes", new string[0], "delayMs", 120, "retryMax", 0),
    "completion", "partial", "stopReason", "worker-error", "entries", entries);
   var watch = Stopwatch.StartNew(); int failures = 0; string stop = null;
   progress(snapshot);
   for (int i = 0; i < codes.Length; ++i) {
    if (cancelled()) { stop = "user-cancel"; break; }
    if (watch.ElapsedMilliseconds >= (mode == "quick" ? 30000 : 90000)) { stop = "session-budget"; break; }
    try { if (validateTarget != null) validateTarget(); }
    catch { stop = "target-changed"; break; }
    ProbeResult result = probe.Read(codes[i]);
    entries.Add(DiagnosticData.Obj("code", DiagnosticData.Code(codes[i]), "state", result.State,
     "nativeType", result.Type, "current", result.Current, "maximumRaw", result.Maximum,
     "win32Error", result.Error.HasValue ? (object)("0x" + result.Error.Value.ToString("X8")) : null,
     "elapsedMs", result.Elapsed, "attempts", 1, "detail", result.Detail));
    failures = result.State == "io-error" || result.State == "invalid-reply" ? failures + 1 : 0;
    progress(snapshot);
    if (failures >= 3) { stop = "transport-failures"; break; }
    Thread.Sleep(120);
   }
   if (stop != null) for (int i = entries.Count; i < codes.Length; ++i)
    entries.Add(DiagnosticData.Obj("code", DiagnosticData.Code(codes[i]), "state", "cancelled", "nativeType", null,
     "current", null, "maximumRaw", null, "win32Error", null, "elapsedMs", null, "attempts", 0, "detail", null));
   snapshot["completion"] = stop == null ? "complete" : "partial";
   snapshot["stopReason"] = stop;
   progress(snapshot);
   return snapshot;
  }
 }

 internal static class DiagnosticDiff {
  static Dictionary<string, object> Dict(object value) { return (Dictionary<string, object>)value; }
  internal static string Compare(Dictionary<string, object> a, Dictionary<string, object> b, bool observationOnly) {
   var at = Dict(a["target"]); var bt = Dict(b["target"]);
   if ((bool)a["synthetic"] != (bool)b["synthetic"] || (string)at["unitKey"] != (string)bt["unitKey"] ||
    (string)at["pnpId"] != (string)bt["pnpId"] || (string)a["captureId"] == (string)b["captureId"])
    throw new InvalidDataException("Снимки относятся к разным устройствам, типам данных или одному захвату.");
   bool contextChanged = DiagnosticData.Serialize(a["context"]) != DiagnosticData.Serialize(b["context"]) ||
    DiagnosticData.Serialize(a["plan"]) != DiagnosticData.Serialize(b["plan"]) ||
    DiagnosticData.Serialize(at) != DiagnosticData.Serialize(bt);
   if (contextChanged && !observationOnly) throw new InvalidDataException("Контекст или план различаются. Для просмотра используйте режим наблюдения.");
   var left = ((IEnumerable)a["entries"]).Cast<Dictionary<string, object>>().ToDictionary(x => (string)x["code"]);
   var right = ((IEnumerable)b["entries"]).Cast<Dictionary<string, object>>().ToDictionary(x => (string)x["code"]);
   var output = new StringBuilder();
   output.AppendLine(contextChanged || (string)a["completion"] != "complete" || (string)b["completion"] != "complete" ?
    "Наблюдение: контекст изменён или снимок неполный; доказательства записи нет." : "Сравнение двух последовательных чтений; запись не разрешается.");
   foreach (string code in left.Keys.Union(right.Keys).OrderBy(x => x)) {
    Dictionary<string, object> x, y;
    if (!left.TryGetValue(code, out x) || !right.TryGetValue(code, out y)) { output.AppendLine(code + "  отсутствует в одном снимке"); continue; }
    string state = (string)x["state"] == (string)y["state"] ? "" : "статус изменился";
    if (state == "" && (string)x["state"] == "ok") {
     if (!Equals(x["nativeType"], y["nativeType"])) state = "тип ответа изменился";
     else if (!Equals(x["current"], y["current"])) state = "значение изменилось";
     else if (!Equals(x["maximumRaw"], y["maximumRaw"])) state = "raw maximum изменился";
    }
    if (state != "") output.AppendLine(code + "  " + x["state"] + ":" + x["current"] + " → " + y["state"] + ":" + y["current"] + "  " + state);
   }
   return output.ToString();
  }
 }

 internal static class DiagnosticSeries {
  internal static string Compare(string[] paths, bool oneFactor) {
   if (paths.Length != 6) throw new ArgumentException("Укажите A0 A1 B0 B1 A2 A3.");
   var snapshots = paths.Select(DiagnosticData.Load).ToArray();
   string[] phases = { "A0", "A1", "B0", "B1", "A2", "A3" };
   var captureIds = new HashSet<string>();
   string caseId = null;
   for (int i = 0; i < 6; ++i) {
    var experiment = (Dictionary<string, object>)snapshots[i]["experiment"];
    if ((string)experiment["phase"] != phases[i] || (string)snapshots[i]["completion"] != "complete" ||
     !captureIds.Add((string)snapshots[i]["captureId"]))
     throw new InvalidDataException("Серия неполная, перепутан порядок фаз или повторён captureId.");
    if (i == 0) caseId = experiment["caseId"] as string;
    if (caseId == null || caseId != experiment["caseId"] as string) throw new InvalidDataException("У снимков разные пункты OSD.");
    if (i > 0) DiagnosticDiff.Compare(snapshots[0], snapshots[i], false);
   }
   var rows = snapshots.Select(s => ((object[])s["entries"]).Cast<Dictionary<string, object>>()
    .ToDictionary(e => (string)e["code"])).ToArray();
   var output = new StringBuilder();
   output.AppendLine("Серия " + caseId + " · " + (oneFactor ? "оператор подтвердил изменение одного пункта" :
    "однофакторность не подтверждена") + " · корреляция не разрешает запись.");
   foreach (string code in rows[0].Keys.OrderBy(x => x)) {
    var r = rows.Select(map => map[code]).ToArray();
    bool ok = r.All(x => (string)x["state"] == "ok");
    bool stableA = ok && Same(r[0], r[1]) && Same(r[0], r[4]) && Same(r[0], r[5]);
    bool stableB = ok && Same(r[2], r[3]);
    bool changed = ok && !Same(r[0], r[2]);
    if (!ok) { if (r.Select(x => x["state"]).Distinct().Count() > 1) output.AppendLine(code + " · меняется статус ответа"); continue; }
    if (!stableA || !stableB) { output.AppendLine(code + " · нестабилен в контрольных повторах"); continue; }
    if (changed) output.AppendLine(code + " · " + r[0]["current"] + " → " + r[2]["current"] + " → " + r[4]["current"] +
     (oneFactor ? " · обратимая корреляция, только кандидат" : " · обратимый сигнал, однофакторность не подтверждена"));
   }
   return output.ToString();
  }
  static bool Same(Dictionary<string, object> x, Dictionary<string, object> y) {
   return Equals(x["state"], y["state"]) && Equals(x["current"], y["current"]) && Equals(x["nativeType"], y["nativeType"]);
  }
 }
}
