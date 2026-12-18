using System;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.UI.Xaml.Controls;

namespace DiscImageStudio.WinUI;

/// <summary>Code-side stand-in for XAML bindings to the shared view models: each registration
/// runs once now and again whenever the named property changes (or on a full refresh).
/// <see cref="Dispose"/> detaches from every source.</summary>
internal sealed class Binder : IDisposable
{
    private readonly List<(INotifyPropertyChanged Source, PropertyChangedEventHandler Handler)> _subscriptions = new();

    /// <summary>Runs <paramref name="apply"/> now and whenever any of <paramref name="properties"/> changes.</summary>
    internal void On(INotifyPropertyChanged source, Action apply, params string[] properties)
    {
        apply();
        var names = new HashSet<string>(properties);
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || names.Contains(e.PropertyName)) apply();
        };
        source.PropertyChanged += handler;
        _subscriptions.Add((source, handler));
    }

    /// <summary>Two-way text: every keystroke is written (UpdateSourceTrigger=PropertyChanged);
    /// a view-model change is shown without moving the caret when the text already matches.</summary>
    internal TextBox TwoWay(TextBox box, INotifyPropertyChanged source, string property, Func<string?> get, Action<string> set)
    {
        On(source, () =>
        {
            string value = get() ?? string.Empty;
            if (box.Text != value) box.Text = value;
        }, property);
        box.TextChanged += (_, _) =>
        {
            if (box.Text != (get() ?? string.Empty)) set(box.Text);
        };
        return box;
    }

    public void Dispose()
    {
        foreach ((INotifyPropertyChanged source, PropertyChangedEventHandler handler) in _subscriptions)
            source.PropertyChanged -= handler;
        _subscriptions.Clear();
    }
}
