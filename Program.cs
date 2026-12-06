using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace ArdorRgbControl {
 internal sealed class TrayApp : ApplicationContext {
  readonly NotifyIcon icon;
  readonly ContextMenuStrip menu = new ContextMenuStrip();
  readonly ToolStripMenuItem status = new ToolStripMenuItem("Чтение состояния…");
  readonly ToolStripMenuItem startup = new ToolStripMenuItem("Запускать вместе с Windows");
  MonitorCenterForm panel;
  bool busy;
  const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
  internal TrayApp() {
   ToolStripManager.Renderer = new DarkRenderer();
   menu.Renderer = ToolStripManager.Renderer;
   menu.Font = new Font("Segoe UI", 10f);
   menu.BackColor = Color.FromArgb(22, 22, 28);
   menu.ForeColor = Color.FromArgb(239, 232, 239);
   status.Enabled = false; menu.Items.Add(status); menu.Items.Add(new ToolStripSeparator());
   Add("Включить", delegate(MonitorConnection c) { c.Set(true); });
   Add("Выключить", delegate(MonitorConnection c) { c.Set(false); });
   var colors = new ToolStripMenuItem("Цвет"); menu.Items.Add(colors);
   string[] names = { "Циркуляция", "Красный", "Зелёный", "Синий", "Жёлтый", "Пурпурный", "Голубой" };
   for (int i = 0; i < names.Length; i++) {
    uint code = (uint)i + 1;
    var item = new ToolStripMenuItem(names[i]); item.Tag = "color:" + code;
    item.Click += async delegate { await Execute(delegate(MonitorConnection c) { c.SetColor(code); c.Set(true); }); };
    colors.DropDownItems.Add(item);
   }
   var modes = new ToolStripMenuItem("Эффект"); menu.Items.Add(modes);
   AddMode(modes, "Статичное свечение", 1); AddMode(modes, "Дыхание", 3);
   menu.Items.Add(new ToolStripSeparator());
   Add("Обновить состояние", null);
   menu.Items.Add("Панель монитора…", null, delegate {
    if (panel == null || panel.IsDisposed) panel = new MonitorCenterForm();
    panel.Show(); panel.Activate();
   });
   using (var key = Registry.CurrentUser.OpenSubKey(RunKey)) startup.Checked = key != null && key.GetValue("ArdorRgbControl") != null;
   startup.Click += delegate {
    try { using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) {
     if (startup.Checked) key.DeleteValue("ArdorRgbControl", false);
     else key.SetValue("ArdorRgbControl", "\"" + Application.ExecutablePath + "\"");
    } startup.Checked = !startup.Checked; }
    catch (Exception e) { MessageBox.Show(e.Message, "Автозапуск ARDOR"); }
   };
   menu.Items.Add(startup);
   menu.Items.Add("Выход", null, delegate { if (!busy) ExitThread(); });
   icon = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath), Text = "ARDOR — управление подсветкой", ContextMenuStrip = menu, Visible = true };
   icon.DoubleClick += async delegate { await Execute(null); };
   var timer = new System.Windows.Forms.Timer { Interval = 100 };
   timer.Tick += async delegate { timer.Stop(); timer.Dispose(); await Execute(null); }; timer.Start();
  }
  void Add(string title, Action<MonitorConnection> action) {
   var item = new ToolStripMenuItem(title); item.Click += async delegate { await Execute(action); }; menu.Items.Add(item);
  }
  void AddMode(ToolStripMenuItem parent, string name, uint code) {
   var item = new ToolStripMenuItem(name); item.Tag = "mode:" + code;
   item.Click += async delegate { await Execute(delegate(MonitorConnection c) { c.SetMode(code); c.Set(true); }); }; parent.DropDownItems.Add(item);
  }
  async Task Execute(Action<MonitorConnection> action) {
   if (busy) return; busy = true; status.Text = "Связь с монитором…";
   foreach (ToolStripItem item in menu.Items) item.Enabled = false;
   try {
    var state = await Task.Run(delegate { return DdcGate.Run(delegate { using (var c = MonitorConnection.Open()) { if (action != null) action(c); return c.ReadSettings(); } }); });
    status.Text = state.Power == 0 ? "Подсветка выключена" : "Подсветка включена";
    icon.Text = "ARDOR — " + status.Text.ToLowerInvariant();
    foreach (ToolStripItem entry in menu.Items) {
     var parent = entry as ToolStripMenuItem; if (parent == null) continue;
     foreach (ToolStripItem child in parent.DropDownItems) {
      var option = child as ToolStripMenuItem; if (option == null) continue;
      option.Checked = (string)option.Tag == "color:" + state.Color || (string)option.Tag == "mode:" + state.Mode;
     }
    }
   } catch (Exception e) {
    status.Text = "Монитор недоступен — обновите состояние";
    icon.ShowBalloonTip(5000, "ARDOR: не удалось выполнить команду", e.Message, ToolTipIcon.Warning);
   } finally { busy = false; foreach (ToolStripItem item in menu.Items) item.Enabled = true; status.Enabled = false; }
  }
  protected override void ExitThreadCore() { if (panel != null) panel.Dispose(); icon.Visible = false; var ownedIcon = icon.Icon; icon.Dispose(); if (ownedIcon != null) ownedIcon.Dispose(); menu.Dispose(); base.ExitThreadCore(); }
 }
 internal static class Program {
  [STAThread] static int Main(string[] args) {
   if (args.Length > 0) {
    try { Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true }); }
    catch (IOException) { }
    try { Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true }); }
    catch (IOException) { }
    if (args[0] == "--diag-worker" && args.Length == 4) return DiagnosticRunner.Worker(args[1], args[2], args[3]);
    if (args[0] == "--diag") return DiagnosticCli.Run(args);
    if (args[0] == "--help") { Console.WriteLine("--on | --off | --toggle | --status | --diag list | --diag snapshot | --diag diff | --diag series"); return 0; }
    if (args[0] != "--on" && args[0] != "--off" && args[0] != "--toggle" && args[0] != "--status") return 2;
    try { return DdcGate.Run(delegate { using (var c = MonitorConnection.Open()) {
     switch(args[0]) { case "--on": c.Set(true); break; case "--off": c.Set(false); break; case "--toggle": c.Set(c.Read() == 0); break; }
     Console.WriteLine(c.ReadSettings()); return 0;
    } }); } catch(Exception e) { Console.Error.WriteLine(e.Message); return 1; }
   }
   bool created;
   using (var mutex = new Mutex(true, @"Local\ArdorRgbControl.Tray", out created)) {
    if (!created) return 0;
    Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); Application.Run(new TrayApp());
   } return 0;
  }
 }
}

