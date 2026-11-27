namespace NeoSync.App;

/// <summary>
/// Applies an AppTheme's classic color roles to a form and its controls, and to the Advanced
/// dropdown menu via a custom renderer (plain BackColor/ForeColor assignment isn't enough for
/// ContextMenuStrip chrome). Deliberately scoped to just that one menu (via its own Renderer
/// property, not the global ToolStripManager.Renderer). "Default" and high contrast reset
/// controls to normal WinForms/system colors.
/// </summary>
internal static class ThemeManager
{
    public static void Apply(Control root, AppTheme theme, ContextMenuStrip? menuToTheme = null,
        Button? accentButton = null, params Control[] excludedControls)
    {
        ClassicPalette? palette = SystemInformation.HighContrast ? null : theme.Palette;
        if (palette is null) ResetRecursive(root, theme, excludedControls);
        else ApplyRecursive(root, theme, palette, accentButton, excludedControls);
        if (menuToTheme is not null) ApplyMenu(menuToTheme, theme);
    }

    public static void ApplyMenu(ContextMenuStrip menu, AppTheme theme)
    {
        ClassicPalette? palette = SystemInformation.HighContrast ? null : theme.Palette;
        if (palette is null)
        {
            menu.Renderer = null; // falls back to the ambient ToolStripManager renderer
            // Clear the previous theme's colors so the native renderer paints the menu itself.
            menu.ResetBackColor();
            menu.ResetForeColor();
            ResetMenuItems(menu.Items, theme);
            return;
        }
        menu.Renderer = new ThemeMenuRenderer(palette);
        menu.BackColor = palette.Menu;
        ApplyMenuItems(menu.Items, theme, palette);
    }

    /// <summary>Uses the theme's InfoWindow/InfoText roles; Default keeps the native tooltip.</summary>
    public static void ApplyToolTip(ToolTip toolTip, AppTheme theme)
    {
        ClassicPalette? palette = SystemInformation.HighContrast ? null : theme.Palette;
        toolTip.Draw -= DrawToolTip;
        toolTip.OwnerDraw = palette is not null;
        toolTip.Tag = palette;
        if (palette is null)
        {
            toolTip.BackColor = SystemColors.Info;
            toolTip.ForeColor = SystemColors.InfoText;
            return;
        }
        toolTip.BackColor = palette.InfoWindow;
        toolTip.ForeColor = palette.InfoText;
        toolTip.Draw += DrawToolTip;
    }

    private static void DrawToolTip(object? sender, DrawToolTipEventArgs e)
    {
        if (sender is not ToolTip { Tag: ClassicPalette palette })
        {
            e.DrawBackground(); e.DrawBorder(); e.DrawText();
            return;
        }
        using (var back = new SolidBrush(palette.InfoWindow)) e.Graphics.FillRectangle(back, e.Bounds);
        using (var border = new Pen(palette.ButtonDkShadow))
            e.Graphics.DrawRectangle(border, e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);
        TextRenderer.DrawText(e.Graphics, e.ToolTipText, e.Font, Rectangle.Inflate(e.Bounds, -3, -1), palette.InfoText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
    }

    private static void ApplyRecursive(Control control, AppTheme theme, ClassicPalette palette,
        Button? accentButton, Control[] excludedControls)
    {
        if (Array.IndexOf(excludedControls, control) >= 0) return;

        switch (control)
        {
            // The one "primary action" button uses the scheme's active title-bar colors.
            case Button btn when btn == accentButton:
                btn.FlatStyle = FlatStyle.Popup;
                btn.UseVisualStyleBackColor = false;
                btn.BackColor = palette.ActiveTitle;
                btn.ForeColor = palette.TitleText;
                btn.FlatAppearance.BorderColor         = palette.ButtonDkShadow;
                btn.FlatAppearance.MouseOverBackColor  = palette.GradientActiveTitle;
                btn.FlatAppearance.MouseDownBackColor  = palette.ActiveTitle;
                break;
            case ButtonBase button when button is Button || button is CheckBox { Appearance: Appearance.Button }:
                button.FlatStyle = FlatStyle.Popup;
                button.UseVisualStyleBackColor = false;
                button.BackColor = palette.ButtonFace;
                button.ForeColor = palette.ButtonText;
                button.FlatAppearance.BorderColor         = palette.ButtonShadow;
                button.FlatAppearance.MouseOverBackColor  = palette.ButtonHilight;
                button.FlatAppearance.MouseDownBackColor  = palette.ButtonShadow;
                if (button is CheckBox)
                    button.FlatAppearance.CheckedBackColor = palette.ButtonHilight;
                break;
            case TreeView tv:
                tv.BackColor = palette.Window;
                tv.ForeColor = palette.WindowText;
                tv.LineColor = palette.ButtonShadow;
                break;
            case SlideToggleButton stb:
                stb.ApplyTheme(theme);
                break;
            case ThemePicker picker:
                picker.ApplyTheme(theme);
                return;
            case TextBoxBase or ListBox or ComboBox:
                control.BackColor = palette.Window;
                control.ForeColor = palette.WindowText;
                break;
            case Label { Enabled: false }:
                control.BackColor = palette.ButtonFace;
                control.ForeColor = palette.GrayText;
                break;
            default:
                control.BackColor = palette.ButtonFace;
                control.ForeColor = palette.ButtonText;
                break;
        }

        foreach (Control child in control.Controls)
            ApplyRecursive(child, theme, palette, accentButton, excludedControls);
    }

    private static void ResetRecursive(Control control, AppTheme theme, Control[] excludedControls)
    {
        if (Array.IndexOf(excludedControls, control) >= 0) return;

        switch (control)
        {
            case ButtonBase button when button is Button || button is CheckBox { Appearance: Appearance.Button }:
                button.FlatStyle = FlatStyle.Standard;
                button.UseVisualStyleBackColor = true;
                button.ForeColor = SystemColors.ControlText;
                break;
            case TreeView tv:
                tv.BackColor = SystemColors.Window;
                tv.ForeColor = SystemColors.WindowText;
                tv.LineColor = Color.Black;
                break;
            case SlideToggleButton stb:
                stb.ApplyTheme(AppTheme.Default);
                break;
            case ThemePicker picker:
                picker.ApplyTheme(theme); // still marks the real selection in high contrast
                return;
            case TextBoxBase or ListBox or ComboBox:
                control.BackColor = SystemColors.Window;
                control.ForeColor = SystemColors.WindowText;
                break;
            default:
                control.BackColor = SystemColors.Control;
                control.ForeColor = SystemColors.ControlText;
                break;
        }

        foreach (Control child in control.Controls)
            ResetRecursive(child, theme, excludedControls);
    }

    /// <summary>Draws an OwnerDrawText tree node's label with the theme's window and selection
    /// colors; Default and high contrast use the system colors.</summary>
    public static void DrawTreeNodeText(DrawTreeNodeEventArgs e, AppTheme theme)
    {
        if (e.Node?.TreeView is not { } tree || e.Bounds.IsEmpty)
        {
            e.DrawDefault = true;
            return;
        }

        ClassicPalette? palette = SystemInformation.HighContrast ? null : theme.Palette;
        bool selected = (e.State & TreeNodeStates.Selected) != 0;
        Color highlight = palette?.Hilight ?? SystemColors.Highlight;
        Color inactiveHighlight = palette?.ButtonShadow ?? SystemColors.ControlDark;
        Color back = selected ? (tree.Focused ? highlight : inactiveHighlight) : tree.BackColor;
        Color fore = selected ? palette?.HilightText ?? SystemColors.HighlightText
            : e.Node.ForeColor.IsEmpty ? tree.ForeColor : e.Node.ForeColor;
        Font font = e.Node.NodeFont ?? tree.Font;
        using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
        TextRenderer.DrawText(e.Graphics, e.Node.Text, font, e.Bounds, fore,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        if ((e.State & TreeNodeStates.Focused) != 0 && tree.Focused)
            ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, fore, back);
    }

    private static void ApplyMenuItems(ToolStripItemCollection items, AppTheme theme, ClassicPalette palette)
    {
        foreach (ToolStripItem item in items)
        {
            item.BackColor = palette.Menu;
            item.ForeColor = palette.MenuText;
            if (item is ToolStripControlHost { Control: ThemePicker picker })
                RecolorPicker(picker, theme, palette.Menu);
            if (item is ToolStripDropDownItem { HasDropDownItems: true } dropDown)
            {
                dropDown.DropDown.BackColor = palette.Menu;
                ApplyMenuItems(dropDown.DropDownItems, theme, palette);
            }
        }
    }

    private static void ResetMenuItems(ToolStripItemCollection items, AppTheme theme)
    {
        // The native renderer paints dropdowns lighter than SystemColors.Menu, so plain items
        // reset to their defaults and hosted controls copy the color it actually paints.
        Color dropDownBack = ProfessionalColors.ToolStripDropDownBackground;
        foreach (ToolStripItem item in items)
        {
            if (item is ToolStripControlHost host)
            {
                host.BackColor = dropDownBack;
                host.ForeColor = SystemColors.MenuText;
            }
            else
            {
                item.ResetBackColor();
                item.ResetForeColor();
            }
            if (item is ToolStripControlHost { Control: ThemePicker picker })
                RecolorPicker(picker, theme, dropDownBack);
            if (item is ToolStripDropDownItem { HasDropDownItems: true } dropDown)
            {
                dropDown.DropDown.ResetBackColor();
                ResetMenuItems(dropDown.DropDownItems, theme);
            }
        }
    }

    // Menu-hosted pickers may show a selection other than the menu's own theme.
    private static void RecolorPicker(ThemePicker picker, AppTheme theme, Color background)
    {
        AppTheme? selected = picker.SelectedTheme;
        picker.ApplyTheme(theme, background);
        picker.SetSelection(selected);
    }

    private sealed class ThemeMenuRenderer(ClassicPalette palette) : ToolStripProfessionalRenderer(new ThemeColorTable(palette))
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? palette.GrayText
                : e.Item.Selected && e.Item is not ToolStripControlHost ? palette.HilightText
                : palette.MenuText;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var shadow = new Pen(palette.ButtonShadow);
            using var hilight = new Pen(palette.ButtonHilight);
            e.Graphics.DrawLine(shadow, 4, y - 1, e.Item.Width - 4, y - 1);
            e.Graphics.DrawLine(hilight, 4, y, e.Item.Width - 4, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Selected == true ? palette.HilightText : palette.MenuText;
            base.OnRenderArrow(e);
        }
    }

    /// <summary>Menu chrome colors; ToolStrip-family controls render through this table rather
    /// than their own BackColor/ForeColor properties.</summary>
    private sealed class ThemeColorTable(ClassicPalette palette) : ProfessionalColorTable
    {
        public override Color MenuItemSelected              => palette.MenuHilight;
        public override Color MenuItemSelectedGradientBegin => palette.MenuHilight;
        public override Color MenuItemSelectedGradientEnd   => palette.MenuHilight;
        public override Color MenuItemPressedGradientBegin  => palette.MenuHilight;
        public override Color MenuItemPressedGradientEnd    => palette.MenuHilight;
        public override Color MenuItemBorder                => palette.ButtonDkShadow;
        public override Color MenuBorder                    => palette.ButtonDkShadow;
        public override Color ImageMarginGradientBegin      => palette.Menu;
        public override Color ImageMarginGradientMiddle     => palette.Menu;
        public override Color ImageMarginGradientEnd        => palette.Menu;
        public override Color ToolStripDropDownBackground   => palette.Menu;
        public override Color SeparatorDark                 => palette.ButtonShadow;
        public override Color SeparatorLight                => palette.ButtonHilight;
        public override Color CheckBackground               => palette.ButtonHilight;
        public override Color CheckSelectedBackground       => palette.ButtonHilight;
        public override Color CheckPressedBackground        => palette.ButtonShadow;
        public override Color ButtonSelectedHighlight       => palette.ButtonHilight;
        public override Color ButtonSelectedBorder          => palette.ButtonShadow;
        public override Color ToolStripBorder               => palette.ButtonShadow;
    }
}
