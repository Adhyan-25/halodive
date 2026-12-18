[CmdletBinding()]
param([switch]$RequireChatPolish)

# Load and lay out WPF without showing a window or constructing Desktop/Native.
$ErrorActionPreference = 'Stop'
$desktopPath = Join-Path $PSScriptRoot '..\desktop'
$runspace = [RunspaceFactory]::CreateRunspace()
$runspace.ApartmentState = [Threading.ApartmentState]::STA
$runspace.ThreadOptions = 'ReuseThread'
$runspace.Open()
$powerShell = [PowerShell]::Create()
$powerShell.Runspace = $runspace
$smoke = @'
param([string]$DesktopPath, [bool]$RequireChatPolish)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

function Assert-Smoke([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

$stream = [IO.File]::OpenRead((Join-Path $DesktopPath 'Shell.xaml'))
try { $window = [System.Windows.Markup.XamlReader]::Load($stream) }
finally { $stream.Dispose() }
Assert-Smoke ($window -is [System.Windows.Window]) 'Shell.xaml did not load as a WPF Window.'

# Check code-behind bindings as well as named controls resolved by iteration.
$contracts = @{}
foreach ($file in Get-ChildItem -LiteralPath $DesktopPath -Filter '*.cs' -File) {
    $code = Get-Content -LiteralPath $file.FullName -Raw
    foreach ($m in [regex]::Matches($code, 'Get<(?<type>\w+)>\("(?<name>\w+)"\)|(?<btn>Btn)\("(?<button>\w+)"\)')) {
        if ($m.Groups['btn'].Success) { $contracts[$m.Groups['button'].Value] = 'Button' }
        else { $contracts[$m.Groups['name'].Value] = $m.Groups['type'].Value }
    }
}
foreach ($name in 'Preview','Guide','Auto','Background','Drive') { $contracts[$name] = 'RadioButton' }
foreach ($name in 'Scroll','Notepad','Zoom') { $contracts[$name] = 'Button' }
foreach ($entry in $contracts.GetEnumerator()) {
    $name = $entry.Key
    $control = $window.FindName($name)
    Assert-Smoke ($null -ne $control -and $control.GetType().Name -eq $contracts[$name]) (
        "Expected a named {0}: {1}" -f $contracts[$name], $name
    )
}

$root = [System.Windows.FrameworkElement]$window.Content
$prompt = $window.FindName('Prompt')
$run = $window.FindName('Run')
$talk = $window.FindName('Talk')
$feed = $window.FindName('Feed')
$homePanel = $window.FindName('Home')
$options = $window.FindName('Options')

function Layout-Shell([double]$Width, [double]$Height) {
    $root.Measure([System.Windows.Size]::new($Width,$Height))
    $root.Arrange([System.Windows.Rect]::new(0,0,$Width,$Height))
    $root.UpdateLayout()
}

Assert-Smoke ($prompt.Focusable -and $prompt.IsTabStop -and $prompt.AcceptsReturn -and
    $prompt.TextWrapping -eq [System.Windows.TextWrapping]::Wrap) 'Composer lost keyboard access or multiline wrapping.'
foreach ($button in $run,$talk) {
    Assert-Smoke ($button.Focusable -and $button.IsTabStop) "$($button.Name) is not keyboard reachable."
}
Assert-Smoke (-not $window.FindName('Hint').IsHitTestVisible) 'The placeholder blocks pointer input to the composer.'
Assert-Smoke ($options.Visibility -eq [System.Windows.Visibility]::Collapsed) 'Settings obscure chat on startup.'
$area = $window.FindName('CommandArea')
$conversation = $window.FindName('Conversation')
Assert-Smoke ($conversation.Visibility -eq 'Collapsed' -and $window.FindName('Greeting').Visibility -eq 'Visible') 'Home should start on the empty greeting.'
Assert-Smoke ($window.FindName('Auto').IsChecked -and $window.FindName('Restricted').IsChecked) 'Expected Auto with Restricted access at startup.'

foreach ($dimensions in @(@($window.Width, $window.Height), @($window.MinWidth, $window.MinHeight))) {
    $width, $height = $dimensions
    # Mirror ShowConversation so the empty and active layouts are both measured.
    [System.Windows.Controls.Grid]::SetRow($area, 0)
    [System.Windows.Controls.Grid]::SetRowSpan($area, 2)
    $conversation.Visibility = 'Collapsed'
    $window.FindName('Greeting').Visibility = $window.FindName('Examples').Visibility = 'Visible'
    Layout-Shell $width $height
    $sizes = '{0}x{1}' -f $width,$height
    $minHitArea = if ($RequireChatPolish) { 40 } else { 32 }
    Assert-Smoke ($prompt.ActualWidth -ge 200 -and $prompt.ActualHeight -ge 48) "Composer too small at $sizes."
    foreach ($button in $run,$talk) {
        Assert-Smoke ($button.ActualWidth -ge $minHitArea -and $button.ActualHeight -ge $minHitArea) (
            "$($button.Name) hit area is too small at $sizes."
        )
    }
    foreach ($name in 'Auto','Preview','Guide','Background','Drive') {
        $option = $window.FindName($name)
        $bounds = $option.TransformToAncestor($root).TransformBounds([System.Windows.Rect]::new(0,0,$option.ActualWidth,$option.ActualHeight))
        Assert-Smoke ($option.IsTabStop -and $option.ActualHeight -ge 28 -and $bounds.Right -le $width -and $bounds.Bottom -le $height) "$name is unreachable at $sizes."
    }
    [System.Windows.Controls.Grid]::SetRow($area, 1)
    [System.Windows.Controls.Grid]::SetRowSpan($area, 1)
    $conversation.Visibility = 'Visible'
    $window.FindName('Greeting').Visibility = $window.FindName('Examples').Visibility = 'Collapsed'
    Layout-Shell $width $height
    Assert-Smoke ($feed.ActualWidth -gt 0 -and $feed.ActualHeight -ge $(if ($RequireChatPolish) { 48 } else { 0.1 })) "Conversation is not visible at $sizes."
    '  {0}: composer {1:0.#}x{2:0.#}; primary {3:0.#}x{4:0.#}; feed {5:0.#}x{6:0.#}' -f $sizes,$prompt.ActualWidth,$prompt.ActualHeight,$run.ActualWidth,$run.ActualHeight,$feed.ActualWidth,$feed.ActualHeight
    if ($RequireChatPolish) {
        $feedBounds = $feed.TransformToAncestor($root).TransformBounds(
            [System.Windows.Rect]::new(0,0,$feed.ActualWidth,$feed.ActualHeight))
        foreach ($element in $prompt,$run,$talk) {
            $bounds = $element.TransformToAncestor($root).TransformBounds(
                [System.Windows.Rect]::new(0,0,$element.ActualWidth,$element.ActualHeight))
            $overlap = [System.Windows.Rect]::Intersect($feedBounds, $bounds)
            Assert-Smoke ($overlap.IsEmpty -or $overlap.Width -le 1 -or $overlap.Height -le 1) (
                "The conversation overlaps $($element.Name) at $sizes."
            )
        }
    }
}

if ($RequireChatPolish) {
    foreach ($name in 'NavHome','History','Settings','Refresh') {
        $button = $window.FindName($name)
        Assert-Smoke ($button -is [System.Windows.Controls.Button] -and
            $button.Focusable -and $button.IsTabStop -and
            $button.ActualWidth -ge 40 -and $button.ActualHeight -ge 40) (
            "$name is absent, not keyboard reachable, or too small."
        )
        $accessibleName = [System.Windows.Automation.AutomationProperties]::GetName($button)
        Assert-Smoke ((-not [string]::IsNullOrWhiteSpace($accessibleName) -or
            [string]$button.Content -match '^[a-zA-Z]') -and
            -not [string]::IsNullOrWhiteSpace([string]$button.ToolTip)) "$name has no accessible label or tooltip."
    }

    $routeName = $window.FindName('RouteName')
    $routeHint = $window.FindName('RouteHint')
    $routeName.Text = 'Local · Ollama'
    $routeHint.Text = 'Using local vision'
    Layout-Shell $window.Width $window.Height
    Assert-Smoke ($routeName -is [System.Windows.Controls.TextBlock] -and
        $routeHint -is [System.Windows.Controls.TextBlock]) 'Model details lost its named route text.'
    $details = $window.FindName('ModelSettings')
    Assert-Smoke ($details.Focusable -and $details.IsTabStop -and $details.ActualHeight -ge 40 -and
        $routeName.ActualWidth -gt 0) 'Model settings are not reachable from the sidebar.'
}

# Inspect the focus trigger without sending keys or acquiring desktop focus.
Assert-Smoke ($null -ne $run.Template) 'The primary action template did not materialize.'
$focusTrigger = @($run.Template.Triggers | Where-Object {
    $_ -is [System.Windows.Trigger] -and $_.Property.Name -eq 'IsKeyboardFocused' -and $_.Value -eq $true
})
Assert-Smoke ($focusTrigger.Count -gt 0) 'The primary action has no explicit keyboard focus indicator.'
$disabledTrigger = @($run.Template.Triggers | Where-Object {
    $_ -is [System.Windows.Trigger] -and $_.Property.Name -eq 'IsEnabled' -and $_.Value -eq $false
})
$opacity = @($disabledTrigger | ForEach-Object Setters | Where-Object {
    $_ -is [System.Windows.Setter] -and $_.Property.Name -eq 'Opacity' -and $null -ne $_.TargetName
}) | Select-Object -First 1
Assert-Smoke ($null -ne $opacity) 'The disabled template must target its visual chrome.'
$run.IsEnabled = $false
$chrome = $run.Template.FindName($opacity.TargetName, $run)
Assert-Smoke ($null -ne $chrome -and $chrome.Opacity -lt 1 -and -not $run.IsEnabled) 'The disabled appearance did not apply.'
$run.IsEnabled = $true
Assert-Smoke ($chrome.Opacity -eq 1 -and $run.IsEnabled) 'Re-enabling did not restore the primary action.'

# Lay out settings independently; do not access or change configuration.
$homePanel.Visibility = [System.Windows.Visibility]::Collapsed
$options.Visibility = [System.Windows.Visibility]::Visible
Layout-Shell $window.Width $window.Height
$provider = $window.FindName('Provider')
Assert-Smoke ($options.ActualWidth -gt 0 -and $options.ActualHeight -gt 0 -and $provider.ActualHeight -gt 0) (
    'Settings or its provider selector collapsed.'
)
"PASS: WPF shell loaded off-screen; $($contracts.Count) control bindings, default/minimum chat layout, focus and disabled styles, and settings layout."
'@
try {
    $null = $powerShell.AddScript($smoke).AddArgument($desktopPath).AddArgument($RequireChatPolish.IsPresent)
    $powerShell.Invoke()
    if ($powerShell.HadErrors) { throw ($powerShell.Streams.Error | Out-String) }
}
finally {
    $powerShell.Dispose()
    $runspace.Dispose()
}
