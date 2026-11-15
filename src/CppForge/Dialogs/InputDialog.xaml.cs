using System.Windows;

namespace CppForge.Dialogs;

public partial class InputDialog : Window
{
    public InputDialog(string title, string prompt, string value = "")
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        ValueBox.Text = value;
        Loaded += (_, _) => { ValueBox.Focus(); ValueBox.SelectAll(); };
    }

    public string Value => ValueBox.Text;

    void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    public static string? Ask(Window owner, string title, string prompt, string value = "")
    {
        var d = new InputDialog(title, prompt, value) { Owner = owner };
        return d.ShowDialog() == true ? d.Value : null;
    }
}
