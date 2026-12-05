using System.Windows;
using ProxiGUI.Localization;
using UserControl = System.Windows.Controls.UserControl;

namespace ProxiGUI.Views;

/// <summary>Вкладка «Справка»: человеческим языком про проксирование и режимы правил.</summary>
public partial class HelpView : UserControl
{
    public HelpView()
    {
        InitializeComponent();
        Loc.Changed += ApplyLocalization;
        Loaded += (_, _) => ApplyLocalization();
    }

    private void ApplyLocalization()
    {
        HelpWhatTitle.Text = Loc.T("HelpWhatTitle");
        HelpWhatText.Text = Loc.T("HelpWhatText");
        HelpHowTitle.Text = Loc.T("HelpHowTitle");
        HelpHowText.Text = Loc.T("HelpHowText");
        HelpModesTitle.Text = Loc.T("HelpModesTitle");
        HelpModeByNameText.Text = Loc.T("HelpModeByNameText");
        HelpModeExactPathText.Text = Loc.T("HelpModeExactPathText");
        HelpModeFolderText.Text = Loc.T("HelpModeFolderText");
    }
}
