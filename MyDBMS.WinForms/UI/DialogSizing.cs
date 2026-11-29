namespace MyDBMS.WinForms.UI;

/// <summary>
/// Keeps dialogs inside the current monitor work area and centers them
/// relative to their owner (or to the monitor when there is no owner).
/// </summary>
internal static class DialogSizing
{
    public static void FitToWorkingArea(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);

        form.Shown += (_, _) =>
        {
            Rectangle workArea = Screen.FromControl(form).WorkingArea;
            const int horizontalMargin = 24;
            const int verticalMargin = 48;

            int maxWidth = Math.Max(1, workArea.Width - horizontalMargin);
            int maxHeight = Math.Max(1, workArea.Height - verticalMargin);
            var maximum = new Size(maxWidth, maxHeight);

            // Avoid a MinimumSize larger than the current monitor can display.
            form.MinimumSize = new Size(
                Math.Min(form.MinimumSize.Width, maximum.Width),
                Math.Min(form.MinimumSize.Height, maximum.Height));
            form.MaximumSize = maximum;

            int width = Math.Min(form.Width, maximum.Width);
            int height = Math.Min(form.Height, maximum.Height);
            if (form.Width != width || form.Height != height)
            {
                form.Size = new Size(width, height);
            }

            // Center using public properties. Form.CenterToParent() is
            // protected and cannot be called from this helper class.
            Rectangle targetArea = form.Owner?.Bounds ?? workArea;
            int left = targetArea.Left + (targetArea.Width - form.Width) / 2;
            int top = targetArea.Top + (targetArea.Height - form.Height) / 2;

            // Keep the entire dialog visible on the current monitor.
            left = Math.Clamp(left, workArea.Left, workArea.Right - form.Width);
            top = Math.Clamp(top, workArea.Top, workArea.Bottom - form.Height);
            form.Location = new Point(left, top);
        };
    }
}
