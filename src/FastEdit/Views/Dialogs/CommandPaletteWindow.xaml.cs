using System.Windows;
using System.Windows.Input;
using FastEdit.Infrastructure;

namespace FastEdit.Views.Dialogs;

public partial class CommandPaletteWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly CommandRegistry _registry;

    public CommandDescriptor? SelectedCommand { get; private set; }

    public CommandPaletteWindow(CommandRegistry registry)
    {
        _registry = registry;
        InitializeComponent();

        CommandList.ItemsSource = registry.Commands;
        if (CommandList.Items.Count > 0)
            CommandList.SelectedIndex = 0;

        Loaded += (s, e) =>
        {
            SearchBox.Focus();
        };
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var results = _registry.Search(SearchBox.Text).ToList();
        CommandList.ItemsSource = results;
        if (results.Count > 0)
            CommandList.SelectedIndex = 0;
    }

    private void ExecuteSelected()
    {
        if (CommandList.SelectedItem is CommandDescriptor cmd)
        {
            SelectedCommand = cmd;
            DialogResult = true;
            Close();
        }
    }

    private void CommandList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ExecuteSelected();
    }

    private void CommandList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ExecuteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Up && CommandList.SelectedIndex <= 0)
        {
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && SearchBox.IsFocused && CommandList.Items.Count > 0)
        {
            var next = CommandList.SelectedIndex < CommandList.Items.Count - 1
                ? CommandList.SelectedIndex + 1
                : 0;
            CommandList.SelectedIndex = next;
            CommandList.ScrollIntoView(CommandList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && SearchBox.IsFocused && CommandList.Items.Count > 0)
        {
            var prev = CommandList.SelectedIndex > 0
                ? CommandList.SelectedIndex - 1
                : CommandList.Items.Count - 1;
            CommandList.SelectedIndex = prev;
            CommandList.ScrollIntoView(CommandList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && SearchBox.IsFocused)
        {
            ExecuteSelected();
            e.Handled = true;
        }
    }
}
