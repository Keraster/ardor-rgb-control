using System.Drawing;
using System.Windows.Forms;

namespace ArdorRgbControl {
 internal sealed class DarkColors : ProfessionalColorTable {
  static readonly Color Background = Color.FromArgb(22, 22, 28);
  static readonly Color Selection = Color.FromArgb(63, 30, 43);
  public override Color ToolStripDropDownBackground { get { return Background; } }
  public override Color ImageMarginGradientBegin { get { return Background; } }
  public override Color ImageMarginGradientMiddle { get { return Background; } }
  public override Color ImageMarginGradientEnd { get { return Background; } }
  public override Color MenuItemSelected { get { return Selection; } }
  public override Color MenuItemSelectedGradientBegin { get { return Selection; } }
  public override Color MenuItemSelectedGradientEnd { get { return Selection; } }
  public override Color MenuItemPressedGradientBegin { get { return Selection; } }
  public override Color MenuItemPressedGradientMiddle { get { return Selection; } }
  public override Color MenuItemPressedGradientEnd { get { return Selection; } }
  public override Color MenuItemBorder { get { return Color.FromArgb(180, 52, 83); } }
  public override Color MenuBorder { get { return Color.FromArgb(65, 40, 52); } }
  public override Color SeparatorDark { get { return Color.FromArgb(55, 48, 60); } }
  public override Color SeparatorLight { get { return Background; } }
  public override Color CheckBackground { get { return Selection; } }
  public override Color CheckSelectedBackground { get { return Selection; } }
  public override Color CheckPressedBackground { get { return Selection; } }
 }
 internal sealed class DarkRenderer : ToolStripProfessionalRenderer {
  internal DarkRenderer() : base(new DarkColors { UseSystemColors = false }) { RoundedEdges = false; }
  protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
   e.TextColor = e.Item.Enabled ? Color.FromArgb(239, 232, 239) : Color.FromArgb(155, 143, 157);
   base.OnRenderItemText(e);
  }
  protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) {
   e.ArrowColor = Color.FromArgb(223, 83, 119); base.OnRenderArrow(e);
  }
 }
}
