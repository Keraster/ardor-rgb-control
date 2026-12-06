using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArdorRgbControl {
 internal static class DiagnosticRunner {
  internal static Process Launch(string target, string mode, string path) {
   var info = new ProcessStartInfo(Application.ExecutablePath,
    "--diag-worker \"" + path + "\" " + target + " " + mode);
   info.UseShellExecute = false; info.CreateNoWindow = true;
   return Process.Start(info);
  }
  internal static int Worker(string path, string target, string mode) {
   try {
    return DdcGate.Run(delegate {
     var selected = DiagnosticInventory.Find(target);
     using (IReadProbe probe = new NativeReadProbe(selected)) {
      File.WriteAllText(path + ".caps", probe.Capabilities);
      DiagnosticScanner.Capture(probe, selected, mode, delegate { return false; },
       delegate(Dictionary<string, object> snapshot) { DiagnosticData.Save(path, snapshot); },
       delegate { var current = DiagnosticInventory.Find(target);
        if (current.DeviceId != selected.DeviceId || current.Bounds != selected.Bounds)
         throw new InvalidOperationException("Цель или видеорежим изменились."); });
     }
     return 0;
    });
   } catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
  }
  internal static Dictionary<string, object> FinishStopped(string path, string reason) {
   if (!File.Exists(path)) return null;
   var snapshot = DiagnosticData.Load(path);
   if ((string)snapshot["completion"] == "complete") return snapshot;
   var plan = (Dictionary<string, object>)snapshot["plan"];
   var codes = (object[])plan["codes"];
   var entries = ((object[])snapshot["entries"]).ToList();
   int next = entries.Count;
   if (next < codes.Length && reason == "native-timeout") {
    entries.Add(DiagnosticData.Obj("code", codes[next++], "state", "timeout", "nativeType", null,
     "current", null, "maximumRaw", null, "win32Error", null, "elapsedMs", 3000, "attempts", 1,
     "detail", "Нативный вызов не вернулся; рабочий процесс остановлен."));
   }
   for (; next < codes.Length; ++next) entries.Add(DiagnosticData.Obj("code", codes[next], "state", "cancelled",
    "nativeType", null, "current", null, "maximumRaw", null, "win32Error", null, "elapsedMs", null, "attempts", 0, "detail", null));
   snapshot["entries"] = entries.ToArray();
   snapshot["completion"] = "partial"; snapshot["stopReason"] = reason;
   DiagnosticData.Save(path, snapshot);
   return snapshot;
  }
 }

 internal sealed class MonitorCenterForm : Form {
  readonly Label targetLabel = new Label();
  readonly Label stateLabel = new Label();
  readonly Label detailsLabel = new Label();
  readonly Button refresh = new Button { Text = "Обновить экран" };
  readonly Button quick = new Button { Text = "Быстрый снимок" };
  readonly Button expanded = new Button { Text = "Расширенный снимок" };
  readonly Button cancel = new Button { Text = "Отмена", Enabled = false };
  readonly Button export = new Button { Text = "Экспорт JSON", Enabled = false };
  readonly Button compare = new Button { Text = "Сравнить файлы…" };
  readonly Button series = new Button { Text = "Серия A/B/A…" };
  readonly Button capabilities = new Button { Text = "Capabilities…", Enabled = false };
  readonly ComboBox phase = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 75 };
  readonly TextBox caseId = new TextBox { Width = 90, Text = "P-01" };
  readonly TextBox observation = new TextBox { Width = 180, Text = "Яркость OSD: 100" };
  readonly DataGridView grid = new DataGridView();
  readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 250 };
  DiagnosticTarget selected;
  Process worker;
  string temporary;
  DateTime started;
  DateTime lastProgress;
  DateTime lastFileWrite;
  string activePhase, activeCase, activeObservation;
  Dictionary<string, object> latest;
  internal MonitorCenterForm() {
   Text = "ARDOR Monitor Control Center — диагностика";
   Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
   MinimumSize = new Size(680, 480); Size = new Size(860, 620);
   StartPosition = FormStartPosition.CenterScreen;
   AutoScaleMode = AutoScaleMode.Dpi;
   BackColor = Color.FromArgb(25, 25, 31); ForeColor = Color.FromArgb(240, 235, 240);
   var tabs = new TabControl { Dock = DockStyle.Fill };
   var page = new TabPage("Диагностика") { BackColor = BackColor, ForeColor = ForeColor };
   tabs.TabPages.Add(page); Controls.Add(tabs);
   var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
   layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
   layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
   layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
   layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
   layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
   page.Controls.Add(layout);
   targetLabel.AutoSize = true; targetLabel.Font = new Font("Segoe UI", 11, FontStyle.Bold);
   stateLabel.AutoSize = true; detailsLabel.AutoSize = true;
   detailsLabel.MaximumSize = new Size(ClientSize.Width - 60, 0);
   Resize += delegate { detailsLabel.MaximumSize = new Size(Math.Max(300, ClientSize.Width - 60), 0); };
   layout.Controls.Add(targetLabel, 0, 0);
   layout.Controls.Add(detailsLabel, 0, 1);
   var commands = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
   commands.Controls.Add(new Label { Text = "Пункт OSD:", AutoSize = true, Margin = new Padding(3, 10, 3, 0) });
   commands.Controls.Add(caseId);
   commands.Controls.Add(new Label { Text = "Этап:", AutoSize = true, Margin = new Padding(3, 10, 3, 0) });
   phase.Items.AddRange(new object[] { "single", "A0", "A1", "B0", "B1", "A2", "A3" });
   phase.SelectedIndex = 0; commands.Controls.Add(phase);
   commands.Controls.Add(new Label { Text = "Наблюдение:", AutoSize = true, Margin = new Padding(3, 10, 3, 0) });
   commands.Controls.Add(observation);
   foreach (Button button in new[] { refresh, quick, expanded, cancel, export, compare, series, capabilities }) {
    button.AutoSize = true; button.FlatStyle = FlatStyle.Flat; button.BackColor = Color.FromArgb(54, 45, 59);
    button.ForeColor = ForeColor; button.Margin = new Padding(3, 5, 6, 5); commands.Controls.Add(button);
   }
   layout.Controls.Add(commands, 0, 2);
   grid.Dock = DockStyle.Fill; grid.ReadOnly = true; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false;
   grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill; grid.BackgroundColor = BackColor;
   grid.ForeColor = Color.Black; grid.Columns.Add("code", "VCP"); grid.Columns.Add("state", "Ответ");
   grid.Columns.Add("type", "Тип"); grid.Columns.Add("current", "Значение");
   grid.Columns.Add("maximum", "Max raw"); grid.Columns.Add("error", "Ошибка");
   layout.Controls.Add(grid, 0, 3); layout.Controls.Add(stateLabel, 0, 4);
   refresh.Click += delegate { FindTarget(); };
   quick.Click += delegate { StartScan("quick"); };
   expanded.Click += delegate {
    if (MessageBox.Show(this, "Расширенный план читает дополнительные стандартные коды. Не трогайте OSD во время прохода. Продолжить?",
     "Диагностика", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) StartScan("expanded");
   };
   cancel.Click += delegate { StopScan("user-cancel"); };
   export.Click += delegate { Export(); };
   compare.Click += delegate { CompareFiles(); };
   series.Click += delegate { CompareSeriesFiles(); };
   capabilities.Click += delegate { ShowCapabilities(); };
   timer.Tick += delegate { Poll(); }; timer.Start();
   Shown += delegate { FindTarget(); };
   FormClosing += delegate(object sender, FormClosingEventArgs e) {
    StopScan("user-cancel");
    if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
   };
   Disposed += delegate { if (temporary != null) { TryDelete(temporary); TryDelete(temporary + ".caps"); } };
  }
  void FindTarget() {
   if (worker != null) return;
   try {
    selected = DiagnosticInventory.Find(null); targetLabel.Text = selected.Label;
    detailsLabel.Text = "Цель: " + selected.Token + " · " + DiagnosticEdid.Describe() + " · DDC/CI: только чтение";
    stateLabel.Text = "Экран выбран. Начните быстрый снимок; изменение настроек здесь невозможно.";
    quick.Enabled = true; expanded.Enabled = latest != null &&
     (string)latest["completion"] == "complete" &&
     (string)((Dictionary<string, object>)latest["plan"])["mode"] == "quick" &&
     (string)((Dictionary<string, object>)latest["target"])["profileId"] == "legacy-skg2728-v1";
   } catch (Exception e) { selected = null; targetLabel.Text = "Экран не выбран";
    detailsLabel.Text = e.Message; stateLabel.Text = "Диагностика недоступна."; quick.Enabled = false; expanded.Enabled = false; }
  }
  void StartScan(string mode) {
   if (worker != null || selected == null) return;
   activePhase = (string)phase.SelectedItem;
   activeCase = caseId.Text.Trim();
   activeObservation = observation.Text.Trim();
   if (activeCase.Length == 0 || activeCase.Length > 80 ||
    !System.Text.RegularExpressions.Regex.IsMatch(activeCase, @"^[A-Za-z0-9][A-Za-z0-9._-]*$")) {
    MessageBox.Show(this, "Укажите ID пункта OSD из чек-листа, например P-01.", "Диагностика"); return;
   }
   if (temporary != null) { TryDelete(temporary); TryDelete(temporary + ".caps"); }
   temporary = Path.Combine(Path.GetTempPath(), "ardor-diagnostic-" + Guid.NewGuid().ToString("N") + ".json");
   try { worker = DiagnosticRunner.Launch(selected.Token, mode, temporary); started = lastProgress = DateTime.UtcNow;
    lastFileWrite = DateTime.MinValue;
    latest = null; grid.Rows.Clear(); stateLabel.Text = "Сканирование: " + mode + "…";
    quick.Enabled = expanded.Enabled = refresh.Enabled = export.Enabled = capabilities.Enabled = phase.Enabled = caseId.Enabled = observation.Enabled = false; cancel.Enabled = true;
   } catch (Exception e) { worker = null; stateLabel.Text = e.Message; }
  }
  void Poll() {
   if (worker == null) return;
   try {
    if (File.Exists(temporary)) {
     DateTime write = File.GetLastWriteTimeUtc(temporary);
     if (write != lastFileWrite) { lastFileWrite = write; lastProgress = DateTime.UtcNow;
      latest = DiagnosticData.Load(temporary); Render(); }
    }
    if (worker.HasExited) { bool success = worker.ExitCode == 0; Finish(success ? null : "worker-error"); return; }
    int budget = latest == null ? 22000 :
     (string)((Dictionary<string, object>)latest["plan"])["mode"] == "quick" ? 33000 : 93000;
    if ((DateTime.UtcNow - started).TotalMilliseconds > budget ||
     latest != null && (DateTime.UtcNow - lastProgress).TotalMilliseconds > 3500) StopScan("native-timeout");
   } catch (Exception e) { stateLabel.Text = "Ошибка чтения результата: " + e.Message; StopScan("worker-error"); }
  }
  void StopScan(string reason) {
   if (worker == null) return;
   try { if (!worker.HasExited) { worker.Kill(); worker.WaitForExit(1000); } } catch { }
   Finish(reason);
  }
  void Finish(string reason) {
   if (worker == null) return;
   worker.Dispose(); worker = null;
   if (reason != null) latest = DiagnosticRunner.FinishStopped(temporary, reason);
   else if (File.Exists(temporary)) latest = DiagnosticData.Load(temporary);
   if (latest != null) {
    var experiment = (Dictionary<string, object>)latest["experiment"];
    experiment["caseId"] = activeCase; experiment["phase"] = activePhase;
    experiment["observation"] = activeObservation.Length == 0 ? null : activeObservation;
    DiagnosticData.Save(temporary, latest);
   }
   if (latest != null) Render(); else stateLabel.Text = "Снимок не получен: связь или привязка недоступна.";
   cancel.Enabled = false; refresh.Enabled = phase.Enabled = caseId.Enabled = observation.Enabled = true; export.Enabled = latest != null;
   capabilities.Enabled = File.Exists(temporary + ".caps");
   try {
    selected = DiagnosticInventory.Find(selected.Token);
    quick.Enabled = true;
    expanded.Enabled = latest != null &&
     (string)latest["completion"] == "complete" &&
     (string)((Dictionary<string, object>)latest["plan"])["mode"] == "quick" &&
     (string)((Dictionary<string, object>)latest["target"])["profileId"] == "legacy-skg2728-v1";
   } catch (Exception e) { selected = null; quick.Enabled = expanded.Enabled = false;
    stateLabel.Text += " · экран изменился: " + e.Message; }
  }
  void Render() {
   if (latest == null) return;
   var plan = (Dictionary<string, object>)latest["plan"];
   var rows = (object[])latest["entries"];
   grid.Rows.Clear();
   foreach (object value in rows) { var row = (Dictionary<string, object>)value;
    grid.Rows.Add(row["code"], row["state"], row["nativeType"], row["current"], row["maximumRaw"], row["win32Error"]);
   }
   var target = (Dictionary<string, object>)latest["target"];
   detailsLabel.Text = "Цель: " + (selected == null ? "неизвестна" : selected.Token) + " · " + DiagnosticEdid.Describe() +
    " · профиль: " + (target["profileId"] ?? "неизвестен") + "\ncapabilities SHA-256: " + target["capabilitiesSha256"];
   stateLabel.Text = rows.Length + "/" + ((object[])plan["codes"]).Length + " ответов · " + latest["completion"] +
    (latest["stopReason"] == null ? "" : " · " + latest["stopReason"]);
  }
  void Export() {
   if (latest == null) return;
   using (var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "ardor-vcp-snapshot.json" })
    if (dialog.ShowDialog(this) == DialogResult.OK) try { DiagnosticData.Save(dialog.FileName, latest); }
     catch (Exception e) { MessageBox.Show(this, e.Message, "Экспорт"); }
  }
  void ShowCapabilities() {
   if (!File.Exists(temporary + ".caps")) return;
   string raw = File.ReadAllText(temporary + ".caps");
   var window = new Form { Text = "Capabilities · только чтение", Size = new Size(800, 450) };
   window.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
    Dock = DockStyle.Fill, Font = new Font("Consolas", 10), Text = DiagnosticCapabilities.Summary(raw) + "\r\n\r\nRAW:\r\n" + raw });
   window.Show(this);
  }
  static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
  void CompareFiles() {
   string a, b;
   using (var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json", Title = "Снимок до" }) {
    if (dialog.ShowDialog(this) != DialogResult.OK) return; a = dialog.FileName;
   }
   using (var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json", Title = "Снимок после" }) {
    if (dialog.ShowDialog(this) != DialogResult.OK) return; b = dialog.FileName;
   }
   try {
    string result;
    try { result = DiagnosticDiff.Compare(DiagnosticData.Load(a), DiagnosticData.Load(b), false); }
    catch (InvalidDataException e) {
     if (MessageBox.Show(this, e.Message + "\nПоказать только для наблюдения?", "Сравнение",
      MessageBoxButtons.YesNo) != DialogResult.Yes) return;
     result = DiagnosticDiff.Compare(DiagnosticData.Load(a), DiagnosticData.Load(b), true);
    }
    var window = new Form { Text = "Сравнение VCP · только наблюдение", Size = new Size(700, 500) };
    window.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
     Dock = DockStyle.Fill, Font = new Font("Consolas", 10), Text = result }); window.Show(this);
   } catch (Exception e) { MessageBox.Show(this, e.Message, "Ошибка сравнения"); }
  }
  void CompareSeriesFiles() {
   string[] phases = { "A0", "A1", "B0", "B1", "A2", "A3" };
   var paths = new string[6];
   for (int i = 0; i < phases.Length; ++i) using (var dialog = new OpenFileDialog {
    Filter = "JSON (*.json)|*.json", Title = "Выберите снимок " + phases[i] }) {
    if (dialog.ShowDialog(this) != DialogResult.OK) return;
    paths[i] = dialog.FileName;
   }
   bool confirmed = MessageBox.Show(this, "Во время серии вы изменили только указанный пункт OSD и затем вернули его?",
    "Однофакторность", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
   try {
    string result = DiagnosticSeries.Compare(paths, confirmed);
    var window = new Form { Text = "Серия A/B/A · кандидаты для проверки", Size = new Size(800, 500) };
    window.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
     Dock = DockStyle.Fill, Font = new Font("Consolas", 10), Text = result }); window.Show(this);
   } catch (Exception e) { MessageBox.Show(this, e.Message, "Серия A/B/A"); }
  }
  protected override void Dispose(bool disposing) {
   if (disposing) { timer.Stop(); StopScan("user-cancel"); timer.Dispose(); }
   base.Dispose(disposing);
  }
 }
}
