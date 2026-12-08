using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.Win32;
using Xunit.Abstractions;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FastEdit.UiTests;

public sealed class EditorWorkflowTests
{
    private readonly ITestOutputHelper _output;

    public EditorWorkflowTests(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "Smoke")]
    public void Open_Edit_And_Save_Updates_The_Actual_File()
    {
        using var app = new DesktopApp(_output);
        var path = app.CreateFile("edit and save.txt", "original\r\n");
        app.Start(path);
        app.WaitForEditor(Path.GetFileName(path));
        app.FocusEditor();
        DesktopApp.Shortcut(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        Keyboard.Type("saved through the UI");
        app.Save();
        DesktopApp.Until(() => File.ReadAllText(path) == "original\r\nsaved through the UI",
            "The edited document was not saved to disk.");
        app.Close();
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public void Replace_All_Changes_And_Saves_Every_Match()
    {
        using var app = new DesktopApp(_output);
        var path = app.CreateFile("replace.txt", "alpha middle alpha");
        app.Start(path);
        app.WaitForEditor(Path.GetFileName(path));
        app.FocusEditor();
        DesktopApp.Shortcut(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_H);
        app.Find("PART_searchTextBox").AsTextBox().Text = "alpha";
        app.Find("PART_replaceTextBox").AsTextBox().Text = "beta";
        app.Find("PART_replaceAllButton").AsButton().Invoke();
        app.WaitForName("StatusText", "Replaced 2 occurrence(s)");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        app.Save();
        DesktopApp.Until(() => File.ReadAllText(path) == "beta middle beta",
            "Replace All did not persist both replacements.");
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public void Text_Hex_Roundtrip_Preserves_UTF8_Bytes()
    {
        using var app = new DesktopApp(_output);
        var path = app.CreateFile("roundtrip.txt", "Tokyo \u6771\u4eac\r\n");
        var original = File.ReadAllBytes(path);
        app.Start(path);
        app.WaitForEditor(Path.GetFileName(path));
        app.Find("EditorMode").AsButton().Invoke();
        app.WaitForName("EditorMode", "Hex");
        app.Find("HexEditor");
        app.Find("EditorMode").AsButton().Invoke();
        app.WaitForName("EditorMode", "Text");
        app.FocusEditor();
        DesktopApp.Shortcut(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        Keyboard.Type("roundtrip");
        app.Save();
        var expected = original.Concat(System.Text.Encoding.UTF8.GetBytes("roundtrip")).ToArray();
        DesktopApp.Until(() => File.ReadAllBytes(path).SequenceEqual(expected),
            "Text/hex switching changed the original UTF-8 bytes or prevented subsequent editing.");
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void Every_Built_In_Theme_Is_Selectable_And_Persists_After_Restart()
    {
        using var app = new DesktopApp(_output);
        var path = app.CreateFile("themes.cs", "public class Tokyo { /* theme preview */ }\r\n");
        app.Start(path);
        app.WaitForEditor(Path.GetFileName(path));
        var themes = app.OpenThemeMenu()
            .FindAllChildren(cf => cf.ByControlType(ControlType.MenuItem))
            .Select(item => item.AutomationId)
            .ToArray();
        Assert.NotEmpty(themes);
        Assert.Contains("Theme.TokyoNight", themes);
        Assert.Contains("Theme.TokyoNightStorm", themes);
        Assert.Contains("Theme.TokyoNightDay", themes);
        foreach (var theme in themes)
        {
            Assert.StartsWith("Theme.", theme);
            var name = theme["Theme.".Length..];
            app.SelectTheme(name);
            app.Snapshot(name);
        }
        app.Close();
        app.Start();
        app.WaitForEditor(Path.GetFileName(path));
        app.WaitForName("ThemeStatus", themes[^1]["Theme.".Length..]);
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void Closing_And_Restarting_Restores_Tabs_And_Unsaved_Edits()
    {
        using var app = new DesktopApp(_output);
        var first = app.CreateFile("first.txt", "first document");
        var second = app.CreateFile("second.txt", "original second document");
        app.Start(first, second);
        app.WaitForEditor(Path.GetFileName(second));
        app.ReplaceDocument("unsaved text restored after shutdown");
        app.Close();
        Assert.Equal("original second document", File.ReadAllText(second));

        app.Start();
        app.WaitForEditor(Path.GetFileName(first));
        app.WaitForEditor(Path.GetFileName(second));
        app.Save();
        DesktopApp.Until(() => File.ReadAllText(second) == "unsaved text restored after shutdown",
            "The restarted application did not restore and save the unsaved document.");
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void Explorer_Menu_Can_Be_Enabled_Used_And_Disabled_From_Settings()
    {
        using var app = new DesktopApp(_output);
        const string verbPath = @"Software\Classes\*\shell\FastEdit";
        using (var existingUser = Registry.CurrentUser.OpenSubKey(verbPath))
            Assert.Null(existingUser);
        using (var existingMachine = Registry.LocalMachine.OpenSubKey(verbPath))
            Assert.Null(existingMachine);
        const string userChoice = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.txt\UserChoice";
        var originalDefault = Registry.GetValue(userChoice, "ProgId", null);
        var path = app.CreateFile("Explorer file & spaces.txt", "opened by the Explorer verb");
        try
        {
            app.Start();
            app.SetExplorerIntegration(true);
            using (var command = Registry.CurrentUser.OpenSubKey(verbPath + @"\command"))
            {
                Assert.NotNull(command);
                Assert.Equal($"\"{app.ExecutablePath}\" \"%1\"", command.GetValue(null));
            }
            app.Close();

            app.StartFromExplorerVerb(path);
            app.WaitForEditor(Path.GetFileName(path));
            app.ReplaceDocument("edited after opening from Explorer");
            app.Save();
            DesktopApp.Until(() => File.ReadAllText(path) == "edited after opening from Explorer",
                "The Explorer verb did not open the selected file for editing.");
            app.SetExplorerIntegration(false);
            using (var verb = Registry.CurrentUser.OpenSubKey(verbPath))
            {
                Assert.NotNull(verb);
                Assert.Equal(string.Empty, verb.GetValue("LegacyDisable"));
            }
            Assert.Equal(originalDefault, Registry.GetValue(userChoice, "ProgId", null));
            app.Close();
        }
        finally
        {
            bool ownsEntry;
            using (var verb = Registry.CurrentUser.OpenSubKey(verbPath))
            {
                ownsEntry = verb != null;
                if (verb != null)
                {
                    Assert.True(string.Equals(
                        app.ExecutablePath, verb.GetValue("FastEditExecutable") as string,
                        StringComparison.OrdinalIgnoreCase),
                        "Refusing to remove an Explorer registration not owned by this test.");
                }
            }
            if (ownsEntry)
                Registry.CurrentUser.DeleteSubKeyTree(verbPath);
        }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void Crash_Recovery_Restores_The_Last_AutoSave()
    {
        using var app = new DesktopApp(_output);
        var path = app.CreateFile("crash.txt", "original on disk");
        const string recovered = "unsaved content recovered after a process crash";
        app.Start(path);
        app.WaitForEditor(Path.GetFileName(path));
        app.ReplaceDocument(recovered);
        DesktopApp.Until(() => HasPublishedAutoSave(app.AutoSaveDirectory, path, recovered.Length),
            "A recoverable autosave was not published before the crash.");
        app.Crash();
        Assert.Equal("original on disk", File.ReadAllText(path));

        app.StartWithRecovery();
        app.WaitForEditor(Path.GetFileName(path));
        app.Save();
        DesktopApp.Until(() => File.ReadAllText(path) == recovered,
            "Crash recovery did not restore and save the autosaved content.");
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void Settings_Shortcut_CtrlComma_Opens_Settings_Window()
    {
        using var app = new DesktopApp(_output);
        var path = app.CreateFile("shortcut.txt", "hello");
        app.Start(path);
        app.WaitForEditor(Path.GetFileName(path));
        app.FocusEditor();

        DesktopApp.Shortcut(VirtualKeyShort.CONTROL, VirtualKeyShort.OEM_COMMA);
        var settingsWindow = app.Find("SettingsWindow");
        Assert.NotNull(settingsWindow);

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        app.FocusEditor();
        app.Close();
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void Tab_Switch_Preserves_Per_Tab_Undo_History()
    {
        using var app = new DesktopApp(_output);
        var first = app.CreateFile("undo-one.txt", "original-one");
        var second = app.CreateFile("undo-two.txt", "original-two");
        app.Start(first, second);
        app.WaitForEditor(Path.GetFileName(second));

        // Edit second tab (single contiguous word = 1 AvalonEdit undo step)
        app.FocusEditor();
        DesktopApp.Shortcut(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        Keyboard.Type("edited");

        // Switch to first tab via Ctrl+1, then back to second tab via Ctrl+2
        DesktopApp.Shortcut(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_1);
        app.WaitForEditor(Path.GetFileName(first));
        DesktopApp.Shortcut(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_2);
        app.WaitForEditor(Path.GetFileName(second));

        // Undo should still revert the edit on tab 2
        app.FocusEditor();
        DesktopApp.Shortcut(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_Z);
        app.Save();
        DesktopApp.Until(() => File.ReadAllText(second) == "original-two",
            "Per-tab undo history was lost after switching tabs.");
        app.Close();
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void Second_Launch_Forwards_File_To_Existing_Window()
    {
        using var app = new DesktopApp(_output);
        var first = app.CreateFile("ipc-first.txt", "first");
        var second = app.CreateFile("ipc-second.txt", "second");
        app.Start(first);
        app.WaitForEditor(Path.GetFileName(first));

        var startInfo = new System.Diagnostics.ProcessStartInfo(app.ExecutablePath)
        {
            WorkingDirectory = Path.GetDirectoryName(app.ExecutablePath)!,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(second);
        using var forwarder = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not launch forwarding process.");

        Assert.True(forwarder.WaitForExit(15_000), "Forwarding FastEdit process did not exit after IPC handoff.");
        app.WaitForEditor(Path.GetFileName(second));
        app.Close();
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void TitleBar_Drag_Moves_Window()
    {
        using var app = new DesktopApp(_output);
        var path = app.CreateFile("drag.txt", "hello");
        app.Start(path);
        app.WaitForEditor(Path.GetFileName(path));
        app.FocusEditor();

        var initialRect = app.WindowBounds;
        // Drag from the empty titlebar region to the left of the caption buttons
        var start = new System.Drawing.Point(initialRect.Right - 220, initialRect.Top + 14);
        var end = new System.Drawing.Point(start.X + 80, start.Y + 50);
        Mouse.Drag(start, end);

        DesktopApp.Until(() =>
        {
            var moved = app.WindowBounds;
            return moved.Left >= initialRect.Left + 40 && moved.Top >= initialRect.Top + 20;
        }, "Dragging the title bar did not move the FastEdit window.");
        app.Close();
    }

    private static bool HasPublishedAutoSave(string directory, string filePath, int expectedCursorOffset)
    {
        if (!Directory.Exists(directory))
            return false;
        try
        {
            foreach (var manifestPath in Directory.GetFiles(directory, "manifest-*.json"))
            {
                using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
                foreach (var entry in manifest.RootElement.EnumerateArray())
                {
                    if (string.Equals(entry.GetProperty("FilePath").GetString(), filePath, StringComparison.OrdinalIgnoreCase) &&
                        entry.GetProperty("IsModified").GetBoolean() &&
                        entry.GetProperty("CursorOffset").GetInt32() == expectedCursorOffset)
                    {
                        var contentFile = entry.GetProperty("ContentFile").GetString() ??
                            throw new InvalidDataException("The autosave manifest has no content file.");
                        if (File.Exists(Path.Combine(directory, contentFile)))
                            return true;
                    }
                }
            }
        }
        catch (FileNotFoundException)
        {
            // Autosave replaces its previous generation while this condition is polled.
        }
        return false;
    }
}
