using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;

namespace NetworkCentral.Ui.ViewModels
{
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        protected void Raise([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        /// <summary>Tells the view that every property may have changed.</summary>
        protected void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object?> _run;
        private readonly Func<bool>? _canRun;

        public RelayCommand(Action<object?> run, Func<bool>? canRun = null)
        {
            _run = run ?? throw new ArgumentNullException(nameof(run));
            _canRun = canRun;
        }

        public RelayCommand(Action run, Func<bool>? canRun = null) : this(_ => run(), canRun)
        {
        }

        public event EventHandler? CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; }
            remove { CommandManager.RequerySuggested -= value; }
        }

        public bool CanExecute(object? parameter) => _canRun?.Invoke() ?? true;

        public void Execute(object? parameter) => _run(parameter);
    }

    /// <summary>The one status pill an item shows.</summary>
    public sealed class Pill
    {
        public Pill(string text, Brush background, Brush foreground)
        {
            Text = text;
            Background = background;
            Foreground = foreground;
        }

        public string Text { get; }

        public Brush Background { get; }

        public Brush Foreground { get; }
    }

    /// <summary>
    /// Pill and port colors. Routine states get quiet, dark-tinted pills; only a failed recovery gets solid
    /// red, matching the rule that only real alarms stand out.
    /// </summary>
    public static class Palette
    {
        public static readonly Brush Text = Make(0xE6, 0xEA, 0xF0);
        public static readonly Brush TextSecondary = Make(0x9A, 0xA6, 0xB5);
        public static readonly Brush TextTertiary = Make(0x84, 0x91, 0xA0);
        public static readonly Brush AlarmText = Make(0xFF, 0x9E, 0x96);
        public static readonly Brush WarnText = Make(0xF0, 0xB9, 0x5A);

        private static readonly Brush QuietGreenBg = Make(0x17, 0x26, 0x1E);
        private static readonly Brush QuietGreenFg = Make(0x7F, 0xCB, 0x98);
        private static readonly Brush AmberBg = Make(0x2E, 0x25, 0x16);
        private static readonly Brush AmberFg = Make(0xF0, 0xB9, 0x5A);
        private static readonly Brush BlueBg = Make(0x16, 0x26, 0x3A);
        private static readonly Brush BlueFg = Make(0x8C, 0xC2, 0xFF);
        private static readonly Brush GreyBg = Make(0x22, 0x28, 0x31);
        private static readonly Brush AlarmBg = Make(0xD3, 0x34, 0x3A);
        private static readonly Brush White = Make(0xFF, 0xFF, 0xFF);

        public static readonly Brush PortDown = Make(0x12, 0x17, 0x1D);
        public static readonly Brush PortDownEdge = Make(0x2A, 0x32, 0x3D);
        public static readonly Brush PortDownNumber = Make(0x6C, 0x78, 0x86);
        public static readonly Brush PortUp = Make(0x1C, 0x30, 0x47);
        public static readonly Brush PortUpEdge = Make(0x2F, 0x53, 0x79);
        public static readonly Brush PortUpNumber = Make(0xCF, 0xE3, 0xFA);
        public static readonly Brush PortQuiet = Make(0x10, 0x14, 0x19);
        public static readonly Brush PortQuietNumber = Make(0x4A, 0x54, 0x60);
        public static readonly Brush PortWarnEdge = AmberFg;
        public static readonly Brush PortAlarmEdge = AlarmBg;

        public static Pill Online(string text = "Online") => new Pill(text, QuietGreenBg, QuietGreenFg);

        public static Pill Warning(string text) => new Pill(text, AmberBg, AmberFg);

        public static Pill Working(string text) => new Pill(text, BlueBg, BlueFg);

        public static Pill Neutral(string text) => new Pill(text, GreyBg, TextSecondary);

        public static Pill Alarm(string text) => new Pill(text, AlarmBg, White);

        private static Brush Make(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
