using System;
using System.Numerics;
using KamiLib.Window;

namespace RancourousIvory.Theme;

/// <summary>ThemedWindow for windows that need KamiLib's Window as their base.</summary>
public abstract class ThemedKamiWindow(string windowName, Vector2 size, bool fixedSize = false) : Window(windowName, size, fixedSize)
{
    private IDisposable? theme;

    public override void PreDraw()
    {
        base.PreDraw();
        theme = MammetTheme.Push();
    }

    public override void PostDraw()
    {
        theme?.Dispose();
        theme = null;
        base.PostDraw();
    }
}
