using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.App;

public sealed partial class QuickBugReportWindow : Window
{
	// 480×500 DIP: keeps the fixed button-bar footer and enough scrollable form area
	// visible at any display density. Form opens at 620×640 by default.
	private const int MinimumWidthDip  = 480;
	private const int MinimumHeightDip = 500;
	private const int FeatureRequestSelectionIndex = 1;

	private readonly string _version;
	private readonly string _build;
	private readonly string _distribution;
	private readonly WindowChromeController _chromeController;
	private QuickFeedbackType _activeFeedbackType = QuickFeedbackType.Bug;
	private string _bugTitle = string.Empty;
	private string _bugDescription = string.Empty;
	private string _featureTitle = string.Empty;
	private string _featureDescription = string.Empty;

	public QuickBugReportWindow(string version, string build, string distribution)
	{
		_version = version;
		_build = build;
		_distribution = distribution;

		InitializeComponent();
		WindowCaptureVisibility.Register(this);

		ExtendsContentIntoTitleBar = true;
		SetTitleBar(AppTitleBar);
		var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
		AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(AppWindow, hwnd, 620, 640);

		// WindowChromeController owns: icon-on-activation, DIP minimum enforcement, XamlRoot
		// scale tracking, and cleanup of all three on Closed. The window's own Close() calls
		// in event handlers are not lifecycle subscriptions, so no additive handler is needed.
		_chromeController = new WindowChromeController(this, RootGrid, MinimumWidthDip, MinimumHeightDip);

		var settings = App.Services.GetRequiredService<ICaptureSettings>();
		RootGrid.RequestedTheme = settings.Theme switch
		{
			AppTheme.Light => ElementTheme.Light,
			AppTheme.Dark => ElementTheme.Dark,
			_ => ElementTheme.Default,
		};

		AppInfoText.Text = AppText.Format("ExtraPrefFeedbackInfo", version, build, distribution,
			System.Runtime.InteropServices.RuntimeInformation.OSDescription);

		FeedbackTypeButtons.SelectedIndex = 0;
		FeedbackTypeButtons.SelectionChanged += OnFeedbackTypeChanged;
		UpdateFeedbackType();
	}

	private void OnFeedbackTextChanged(object sender, Microsoft.UI.Xaml.Controls.TextChangedEventArgs e)
	{
		UpdateSubmitState();
	}

	private void OnFeedbackTypeChanged(object sender, SelectionChangedEventArgs e)
	{
		StoreActiveDraft();
		_activeFeedbackType = SelectedFeedbackType;
		LoadActiveDraft();
		UpdateFeedbackType();
	}

	private void UpdateFeedbackType()
	{
		var isFeatureRequest = SelectedFeedbackType == QuickFeedbackType.FeatureRequest;
		HeadingText.Text = isFeatureRequest ? AppText.Get("ExtraPrefFeatureHeading") : AppText.Get("ExtraPrefBugHeading");
		TitleBox.Header = isFeatureRequest ? AppText.Get("ExtraPrefFeatureTitle") : AppText.Get("ExtraPrefBugTitle");
		TitleBox.PlaceholderText = isFeatureRequest ? AppText.Get("ExtraPrefIdea") : AppText.Get("ExtraPrefProblem");
		AutomationProperties.SetName(TitleBox, isFeatureRequest ? AppText.Get("ExtraPrefFeatureLabel") : AppText.Get("ExtraPrefBugTitle"));
		DescriptionBox.Header = isFeatureRequest ? AppText.Get("ExtraPrefFeaturePrompt") : AppText.Get("ExtraPrefBugPrompt");
		DescriptionBox.PlaceholderText = isFeatureRequest
			? AppText.Get("ExtraPrefFeaturePlaceholder")
			: AppText.Get("ExtraPrefBugPlaceholder");
		AutomationProperties.SetName(
			DescriptionBox,
			isFeatureRequest ? AppText.Get("ExtraPrefFeatureDetails") : AppText.Get("ExtraPrefBugPrompt"));
		var submit = isFeatureRequest ? AppText.Get("ExtraPrefRequestFeature") : AppText.Get("ExtraPrefFileBug");
		SubmitFeedbackButton.Content = submit;
		AutomationProperties.SetName(SubmitFeedbackButton, submit);
		var caption = isFeatureRequest ? AppText.Get("ExtraPrefFeatureCaption") : AppText.Get("ExtraPrefBugCaption");
		Title = AppText.Format("ExtraPrefFeedbackWindow", caption);
		AppTitleBar.Title = caption;
		UpdateSubmitState();
	}

	private void UpdateSubmitState()
	{
		SubmitFeedbackButton.IsEnabled =
			!string.IsNullOrWhiteSpace(TitleBox.Text) &&
			!string.IsNullOrWhiteSpace(DescriptionBox.Text);
	}

	private void StoreActiveDraft()
	{
		if (_activeFeedbackType == QuickFeedbackType.Bug)
		{
			_bugTitle = TitleBox.Text;
			_bugDescription = DescriptionBox.Text;
		}
		else
		{
			_featureTitle = TitleBox.Text;
			_featureDescription = DescriptionBox.Text;
		}
	}

	private void LoadActiveDraft()
	{
		if (_activeFeedbackType == QuickFeedbackType.Bug)
		{
			TitleBox.Text = _bugTitle;
			DescriptionBox.Text = _bugDescription;
		}
		else
		{
			TitleBox.Text = _featureTitle;
			DescriptionBox.Text = _featureDescription;
		}
	}

	private void OnCancelClicked(object sender, RoutedEventArgs e)
	{
		Close();
	}

	private void OnSubmitFeedbackClicked(object sender, RoutedEventArgs e)
	{
		var issueUri = QuickBugReport.BuildQuickRequestUri(
			SelectedFeedbackType,
			TitleBox.Text.Trim(),
			DescriptionBox.Text.Trim(),
			_version,
			_build,
			_distribution);

		Process.Start(new ProcessStartInfo(issueUri.ToString()) { UseShellExecute = true });
		Close();
	}

	private QuickFeedbackType SelectedFeedbackType =>
		FeedbackTypeButtons.SelectedIndex == FeatureRequestSelectionIndex
			? QuickFeedbackType.FeatureRequest
			: QuickFeedbackType.Bug;
}
