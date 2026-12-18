namespace GameLocker.Services;

public readonly record struct KeyboardShortcut(int Key, int Mods);

internal enum ShortcutAction { Launcher, Library, Dock, Fullscreen }

/// <summary>一次同步整组快捷键，录制冲突检查、低级钩子和系统热键使用同一套匹配规则。</summary>
internal sealed class KeyboardShortcuts(KeyboardShortcut launcher, KeyboardShortcut library,
    KeyboardShortcut dock, KeyboardShortcut fullscreen)
{
    internal static readonly ShortcutAction[] Actions = Enum.GetValues<ShortcutAction>();
    internal KeyboardShortcut this[ShortcutAction action] => action switch
    {
        ShortcutAction.Launcher => launcher,
        ShortcutAction.Library => library,
        ShortcutAction.Dock => dock,
        ShortcutAction.Fullscreen => fullscreen,
        _ => default
    };

    internal ShortcutAction? Match(KeyboardShortcut key, ShortcutAction? except = null)
    {
        if (key.Key == 0) return null;
        foreach (var action in Actions)
            if (action != except && this[action] == key) return action;
        return null;
    }
}
