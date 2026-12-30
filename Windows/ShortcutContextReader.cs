using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using ShortcutSensei.Catalog;

namespace ShortcutSensei.Windows;

internal sealed class ShortcutContextReader
{
    private readonly HashSet<nint> _preparedRenderers = [];

    internal static ShortcutContext SupportedContext(string? executable) => executable?.ToLowerInvariant() switch
    {
        "code.exe" or "code - insiders.exe" => ShortcutContext.VsCodeTerminal,
        "chrome.exe" => ShortcutContext.ChromeDevTools,
        _ => ShortcutContext.None
    };

    // UI Automation providers run in other processes. Call this from a worker thread.
    internal ShortcutContext Read(nint window, ShortcutContext supported)
    {
        if (supported == ShortcutContext.None || NativeMethods.GetForegroundWindow() != window)
            return ShortcutContext.None;

        try
        {
            var context = ReadElement(AutomationElement.FocusedElement, window, supported);
            if (context == ShortcutContext.None)
                PrepareRenderers(window);
            return context;
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException
            or InvalidOperationException or UnauthorizedAccessException)
        {
            // Focus can leave the element while traversing its ancestry.
        }

        return ShortcutContext.None;
    }

    internal void PrepareRenderers(nint window)
    {
        var renderers = new HashSet<nint>();
        var windowClass = new StringBuilder(128);
        NativeMethods.EnumChildWindows(window, (child, _) =>
        {
            if (NativeMethods.GetClassName(child, windowClass, windowClass.Capacity) != 0 &&
                windowClass.ToString() == "Chrome_RenderWidgetHostHWND")
                renderers.Add(child);
            return true;
        }, 0);

        _preparedRenderers.IntersectWith(renderers);
        foreach (nint renderer in renderers)
        {
            if (_preparedRenderers.Contains(renderer))
                continue;

            // Chromium builds the renderer's accessibility tree on demand.
            var host = AutomationElement.FromHandle(renderer);
            if (TreeWalker.RawViewWalker.GetFirstChild(host)?.Current.ControlType is not null)
                _preparedRenderers.Add(renderer);
        }
    }

    internal static ShortcutContext ReadElement(AutomationElement? element, nint window, ShortcutContext supported)
    {
        var walker = TreeWalker.ControlViewWalker;
        for (int depth = 0; depth < 24 && element is not null; depth++, element = walker.GetParent(element))
        {
            var properties = element.Current;
            var type = properties.ControlType;
            if (properties.NativeWindowHandle == window || type == ControlType.Window)
                break;

            if (supported == ShortcutContext.VsCodeTerminal && type == ControlType.Edit &&
                properties.ClassName.Contains("xterm-helper-textarea", StringComparison.Ordinal))
                return supported;

            // Chromium exposes the document URL as its UI Automation Value.
            if (supported == ShortcutContext.ChromeDevTools && type == ControlType.Document &&
                element.GetCurrentPropertyValue(ValuePattern.ValueProperty, ignoreDefaultValue: true) is string url &&
                url.StartsWith("devtools://devtools/", StringComparison.OrdinalIgnoreCase))
                return supported;
        }

        return ShortcutContext.None;
    }
}
