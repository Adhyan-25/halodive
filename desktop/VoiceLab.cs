using System;
using System.IO;
using System.Linq;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Halodive
{
sealed partial class Desktop
{
    Grid voiceLab;
    SpeechRecognitionEngine labSpeech;
    DispatcherTimer labTimeout;
    UIElement[] labSiblings;
    bool[] labEnabled;
    static readonly string[] LabPhrases = { "scroll down", "scroll up", "open details", "close details", "search people", "stop listening" };

    static SpeechRecognitionEngine LabRecognizer()
    {
        var english = SpeechRecognitionEngine.InstalledRecognizers()
            .FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en");
        if (english == null) throw new InvalidOperationException("Windows English speech recognition is not installed.");
        var engine = new SpeechRecognitionEngine(english);
        try
        {
            var grammar = new GrammarBuilder { Culture = english.Culture };
            grammar.Append(new Choices(LabPhrases));
            engine.LoadGrammar(new Grammar(grammar));
            return engine;
        }
        catch { engine.Dispose(); throw; }
    }

    internal static void VerifyVoiceLab()
    {
        using (var wave = new MemoryStream())
        using (var synth = new SpeechSynthesizer())
        using (var engine = LabRecognizer())
        {
            synth.SetOutputToWaveStream(wave);
            synth.Speak("open details");
            wave.Position = 0;
            engine.SetInputToWaveStream(wave);
            var result = engine.Recognize(TimeSpan.FromSeconds(6));
            if (result == null || result.Text != "open details" || result.Confidence < 0.60 ||
                LabPhrases.Contains("open browser"))
                throw new InvalidOperationException("Voice Lab synthetic speech check failed.");
        }
    }

    void StartVoiceLab()
    {
        OpenDirectory(true);
    }

    void OpenDirectory(bool listen)
    {
        if (closing || voiceLab != null || talking || finishingVoice || process != null || handsFree) return;
        var root = Get<Grid>("WorkspaceLayout");
        var pane = new Grid { Focusable = true };
        pane.SetResourceReference(Panel.BackgroundProperty, "Page");
        pane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        pane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        pane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        pane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var titlebar = new Border(); titlebar.SetResourceReference(Border.BackgroundProperty, "Page");
        var titleText = new TextBlock { Text = "Directory", FontSize = 12, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        var close = new Button { Content = "×", Width = 30, MinHeight = 26, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), ToolTip = "Exit Voice Lab" };
        var stop = new Button { Content = "Stop listening", MinHeight = 26, Padding = new Thickness(9, 2, 9, 2) };
        var titleDock = new DockPanel { Margin = new Thickness(8, 2, 8, 2) };
        DockPanel.SetDock(close, Dock.Right); DockPanel.SetDock(stop, Dock.Left);
        titleDock.Children.Add(close); titleDock.Children.Add(stop); titleDock.Children.Add(titleText); titlebar.Child = titleDock;
        Grid.SetColumnSpan(titlebar,2); pane.Children.Add(titlebar);

        var sidebar = new DockPanel { Margin = new Thickness(0), LastChildFill = true };
        sidebar.SetResourceReference(Panel.BackgroundProperty, "Sidebar"); Grid.SetRow(sidebar, 1); Grid.SetColumn(sidebar, 0); pane.Children.Add(sidebar);
        var sideStack = new StackPanel { Margin = new Thickness(14, 16, 12, 14) }; DockPanel.SetDock(sideStack,Dock.Top); sidebar.Children.Add(sideStack);
        var brand = new DockPanel { Margin = new Thickness(0, 0, 0, 24) };
        var logo = Get<Image>("Logo");
        if (logo != null && logo.Source != null)
        {
            var mark = new Image { Width = 35, Height = 31, Source = logo.Source, Stretch = Stretch.Uniform,
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(-9) };
            DockPanel.SetDock(mark, Dock.Left); brand.Children.Add(mark);
        }
        var brandName = new TextBlock { Text = "Halodive", FontWeight = FontWeights.SemiBold, FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9,0,0,0) };
        brandName.SetResourceReference(TextBlock.ForegroundProperty, "Ink"); brand.Children.Add(brandName); sideStack.Children.Add(brand);
        var peopleLabel = new TextBlock { Text="PEOPLE", FontSize=10, FontWeight=FontWeights.SemiBold, Margin=new Thickness(2,0,0,8) };
        peopleLabel.SetResourceReference(TextBlock.ForegroundProperty,"Muted"); sideStack.Children.Add(peopleLabel);
        var nav = new StackPanel(); sideStack.Children.Add(nav);
        var search = new TextBox { Height = 36, Margin = new Thickness(0, 0, 0, 10), ToolTip = "Search people by name, role or company" };
        search.SetResourceReference(Control.BackgroundProperty, "Input"); search.SetResourceReference(Control.ForegroundProperty, "Ink");
        System.Windows.Automation.AutomationProperties.SetName(search, "Search people");
        var main = new Grid { Margin = new Thickness(30, 20, 28, 20) };
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(main, 1); Grid.SetColumn(main, 1); pane.Children.Add(main);
        var heading = new DockPanel { Margin = new Thickness(0,0,0,17) };
        var title = new TextBlock { Text = "Directory", FontSize = 22, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        var count = new TextBlock { Text = "People", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9,3,0,0) };
        count.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); heading.Children.Add(title); heading.Children.Add(count);
        Grid.SetRow(heading,0); main.Children.Add(heading);
        var searchRow = new DockPanel { Margin = new Thickness(0,0,0,10) };
        var micGlyph = new TextBlock { Text = "\uE721", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15, Width = 25, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        micGlyph.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var searchFrame = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), Padding = new Thickness(6,0,7,0) };
        searchFrame.SetResourceReference(Border.BackgroundProperty, "Input"); searchFrame.SetResourceReference(Border.BorderBrushProperty, "Line");
        var searchGrid = new Grid(); searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(31) }); searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchGrid.Children.Add(micGlyph); Grid.SetColumn(search,1); search.Margin = new Thickness(0); search.BorderThickness = new Thickness(0); search.Padding = new Thickness(6,0,6,0); search.Height = 40; search.ToolTip = "Search people"; searchGrid.Children.Add(search); searchFrame.Child=searchGrid;
        var searchHint = new TextBlock { Text="Search people", Margin=new Thickness(12,0,0,0),
            VerticalAlignment=VerticalAlignment.Center, IsHitTestVisible=false };
        searchHint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        Grid.SetColumn(searchHint,1); searchGrid.Children.Add(searchHint);
        searchRow.Children.Add(searchFrame); Grid.SetRow(searchRow,1); main.Children.Add(searchRow);
        var columns = new Grid { Margin = new Thickness(6,0,10,6) };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) }); columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) }); columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
        string[] labels = { "", "Name", "Role", "Company" };
        for (int i=0;i<labels.Length;i++) { var t = new TextBlock { Text=labels[i], FontSize=10, Margin=new Thickness(4,0,0,0) }; t.SetResourceReference(TextBlock.ForegroundProperty,"Muted"); Grid.SetColumn(t,i); columns.Children.Add(t); }
        Grid.SetRow(columns,2); main.Children.Add(columns);
        var divider = new Border { Height=1, VerticalAlignment=VerticalAlignment.Top }; divider.SetResourceReference(Border.BackgroundProperty,"Line"); Grid.SetRow(divider,3); main.Children.Add(divider);
        var peopleScroll = new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
        peopleScroll.ScrollChanged += delegate {
            columns.Margin = new Thickness(7,0,10 + Math.Max(0,peopleScroll.ActualWidth - peopleScroll.ViewportWidth),6);
        };
        var people = new StackPanel(); peopleScroll.Content=people; Grid.SetRow(peopleScroll,3); main.Children.Add(peopleScroll);
        var detail = new Border { Visibility=Visibility.Collapsed, Padding=new Thickness(13,9,13,9), Margin=new Thickness(0,8,0,0), CornerRadius=new CornerRadius(9) };
        detail.SetResourceReference(Border.BackgroundProperty,"Stripe");
        var detailPanel = new DockPanel();
        var detailClose = new Button { Content="Close details", FontSize=10, MinHeight=30, Padding=new Thickness(8,3,8,3), Margin=new Thickness(8,0,0,0) };
        DockPanel.SetDock(detailClose,Dock.Right); detailPanel.Children.Add(detailClose);
        var detailText = new TextBlock { TextWrapping=TextWrapping.Wrap, FontSize=12, VerticalAlignment=VerticalAlignment.Center };
        detailText.SetResourceReference(TextBlock.ForegroundProperty,"Ink"); detailPanel.Children.Add(detailText); detail.Child=detailPanel;
        Grid.SetRow(detail,4); main.Children.Add(detail);
        var status = new TextBlock { Text=listen ? "Listening locally · Say “search people” or “open details”." : "Voice Lab · Sample directory",
            TextWrapping=TextWrapping.Wrap, VerticalAlignment=VerticalAlignment.Bottom, FontSize=12, Margin=new Thickness(17,10,16,20) };
        status.SetResourceReference(TextBlock.ForegroundProperty,"Muted"); DockPanel.SetDock(status,Dock.Bottom); sidebar.Children.Add(status);

        string[,] records = {
            {"Amara Okafor","Head of Partnerships","Lumen","Today · 9:42 AM","Partnerships lead at Lumen. Added to your directory today."},
            {"Ben Haddad","Engineer","Kitehouse","Yesterday","Engineering at Kitehouse. Focus: desktop systems."},
            {"Chloe Martin","Designer","Northwind","Dec 12","Product designer at Northwind."},
            {"Daniel Ruiz","Sales","Fieldline","Dec 11","Sales at Fieldline. Works across client partnerships."},
            {"Jev Lindqvist","Research lead","Kitehouse","Dec 09","Leads research at Kitehouse."},
            {"Mira Sato","Product","Lumen","Dec 06","Product at Lumen."},
            {"Noah Becker","Finance","Fieldline","Dec 03","Finance at Fieldline."},
            {"Priya Shah","Operations","Northwind","Nov 28","Operations at Northwind."},
            {"Mei Tang","Designer","Lumen","Nov 22","Creates design systems."},
            {"Tim Walker","Sales","Kitehouse","Nov 20","Coordinates sales."},
            {"Erin Patel","Product","Northwind","Nov 18","Leads product discovery."},
            {"Hugo Diaz","Engineer","Fieldline","Nov 14","Builds internal tools."}
        };
        string[] groups = { "All People", "Favorites", "Recently Added", "Team", "Clients", "Partners", "Press" };
        int[] groupCounts = { records.GetLength(0), 3, 3, 4, 3, 3, 3 };
        string selectedGroup = "All People";
        int selected = 0;
        Button selectedRowButton = null;
        Button selectedNav = null;
        Action<FrameworkElement> showHalo = target =>
        {
            if (target == null || !target.IsVisible || target.ActualWidth <= 0 || target.ActualHeight <= 0) return;
            Point screen = target.PointToScreen(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
            ActionHalo.Show((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
        };
        Action showDetail = () =>
        {
            if (selectedRowButton == null) return;
            detailText.Text = records[selected,0] + "  ·  " + records[selected,1] + " at " + records[selected,2] + "\n" + records[selected,4] + "\nAdded " + records[selected,3];
            detail.Visibility = Visibility.Visible; showHalo(selectedRowButton != null ? (FrameworkElement)selectedRowButton : search);
        };
        Action render = () =>
        {
            people.Children.Clear(); int shown=0; string q=search.Text.Trim();
            searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            selectedRowButton = null;
            detail.Visibility = Visibility.Collapsed;
            for (int i=0;i<records.GetLength(0);i++)
            {
                bool match = (records[i,0]+" "+records[i,1]+" "+records[i,2]).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0;
                if (selectedGroup=="Favorites") match &= i==0 || i==2 || i==6;
                else if (selectedGroup=="Recently Added") match &= i<=2;
                else if (selectedGroup=="Team") match &= i==1 || i==2 || i==4 || i==5;
                else if (selectedGroup=="Clients") match &= i==0 || i==3 || i==6;
                else if (selectedGroup=="Partners") match &= i==0 || i==4 || i==7;
                else if (selectedGroup=="Press") match &= i==2 || i==3 || i==7;
                if (!match) continue;
                int index=i; var rowButton = new Button { Padding=new Thickness(5,3,8,3), MinHeight=46, HorizontalContentAlignment=HorizontalAlignment.Stretch, Background=Brushes.Transparent, BorderThickness=new Thickness(0), Tag=i };
                var rowGrid=new Grid { MinHeight=43 }; rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(42) }); rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) }); rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(145) }); rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(116) });
                var colors = new[] { new byte[]{55,151,126}, new byte[]{76,118,174}, new byte[]{145,104,172}, new byte[]{78,153,132}, new byte[]{199,117,65}, new byte[]{173,143,56}, new byte[]{101,124,151}, new byte[]{174,83,120} };
                byte[] c=colors[i % colors.Length]; var badge=new Border { Width=28,Height=28,CornerRadius=new CornerRadius(15),Background=new SolidColorBrush(Color.FromRgb(c[0],c[1],c[2])),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(2,0,0,0) };
                string[] parts=records[i,0].Split(' '); var initials=new TextBlock { Text=parts[0].Substring(0,1)+parts[parts.Length-1].Substring(0,1),Foreground=Brushes.White,FontSize=9,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center }; badge.Child=initials; rowGrid.Children.Add(badge);
                TextBlock name = new TextBlock { Text=records[i,0], FontSize=12, FontWeight=FontWeights.SemiBold, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(3,0,6,0), TextTrimming=TextTrimming.CharacterEllipsis }; name.SetResourceReference(TextBlock.ForegroundProperty,"Ink"); Grid.SetColumn(name,1); rowGrid.Children.Add(name);
                TextBlock role = new TextBlock { Text=records[i,1], FontSize=11, VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis }; role.SetResourceReference(TextBlock.ForegroundProperty,"Muted"); Grid.SetColumn(role,2); rowGrid.Children.Add(role);
                TextBlock company = new TextBlock { Text=records[i,2], FontSize=11, VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis }; company.SetResourceReference(TextBlock.ForegroundProperty,"Muted"); Grid.SetColumn(company,3); rowGrid.Children.Add(company);
                rowButton.Content=rowGrid; if (shown%2==1) rowButton.SetResourceReference(Control.BackgroundProperty,"Stripe");
                rowButton.Click+=(s,e)=>{selected=index;selectedRowButton=rowButton;showDetail();}; if(shown==0){selectedRowButton=rowButton; selected=index;} people.Children.Add(rowButton); shown++;
            }
            count.Text = shown + (shown == 1 ? " person" : " people");
            if (shown==0) { var empty=new TextBlock { Text="No people match this search.",Margin=new Thickness(15,18,0,0),FontSize=12 }; empty.SetResourceReference(TextBlock.ForegroundProperty,"Muted"); people.Children.Add(empty); }
            peopleScroll.ScrollToTop();
        };
        foreach (int i in Enumerable.Range(0,groups.Length))
        {
            int groupIndex=i; var navButton=new Button { Content=groups[i]+"     "+groupCounts[i], HorizontalContentAlignment=HorizontalAlignment.Left, MinHeight=36, Padding=new Thickness(9,5,7,5), Margin=new Thickness(0,0,0,3), Background=Brushes.Transparent, FontSize=12 };
            if (i==0) { selectedNav=navButton; navButton.SetResourceReference(Control.BackgroundProperty,"Page"); }
            navButton.Click+=(s,e)=>{selectedGroup=groups[groupIndex]; if(selectedNav!=null)selectedNav.Background=Brushes.Transparent; selectedNav=navButton; navButton.SetResourceReference(Control.BackgroundProperty,"Page"); render(); showHalo(navButton);};
            nav.Children.Add(navButton);
        }
        Action closeDetails=()=>{detail.Visibility=Visibility.Collapsed; showHalo(detailClose);};
        detailClose.Click+=(s,e)=>closeDetails();
        search.TextChanged+=(s,e)=>render();
        stop.Click+=(s,e)=>{showHalo(stop); EndVoiceLab();}; close.Click+=(s,e)=>{showHalo(close); EndVoiceLab();};
        pane.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){e.Handled=true;EndVoiceLab();}};
        search.GotKeyboardFocus+=(s,e)=>search.SelectAll();
        search.ToolTip="Search people by name, role or company. Say ‘search people’ to focus.";
        render();
        Action scrollDown=()=>{peopleScroll.ScrollToVerticalOffset(Math.Min(peopleScroll.ScrollableHeight,peopleScroll.VerticalOffset+Math.Max(80,peopleScroll.ViewportHeight*.8)));showHalo(peopleScroll);};
        Action scrollUp=()=>{peopleScroll.ScrollToVerticalOffset(Math.Max(0,peopleScroll.VerticalOffset-Math.Max(80,peopleScroll.ViewportHeight*.8)));showHalo(peopleScroll);};
        Action openDetails=()=>showDetail();
        Action focusSearch=()=>{search.Focus();search.CaretIndex=search.Text.Length;showHalo(search);};
        Action stopListening=()=>{showHalo(stop);EndVoiceLab();};
        try
        {
            if (listen)
            {
            labSpeech = LabRecognizer();
            var engine = labSpeech;
            engine.SetInputToDefaultAudioDevice();
            engine.SpeechRecognized += (s, e) =>
            {
                if (e.Result.Confidence < 0.60) return;
                var words = e.Result.Text;
                w.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (labSpeech != engine || voiceLab != pane) return;
                    switch (words)
                    {
                        case "open details": openDetails(); break;
                        case "close details": closeDetails(); break;
                        case "scroll down": scrollDown(); break;
                        case "scroll up": scrollUp(); break;
                        case "search people": focusSearch(); break;
                        case "stop listening": stopListening(); return;
                    }
                }));
            };
            }
            Stop();
            poll.Stop();
            voiceLab = pane;
            labSiblings = root.Children.OfType<UIElement>().ToArray();
            labEnabled = labSiblings.Select(el => el.IsEnabled).ToArray();
            foreach (var el in labSiblings) el.IsEnabled = false;
            Grid.SetRowSpan(pane, Math.Max(1,root.RowDefinitions.Count));
            Grid.SetColumnSpan(pane, Math.Max(1,root.ColumnDefinitions.Count));
            Panel.SetZIndex(pane, 50);
            root.Children.Add(pane);
            pane.Focus();
            labTimeout = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            labTimeout.Tick += (s, e) => EndVoiceLab();
            labTimeout.Start();
            if (listen) labSpeech.RecognizeAsync(RecognizeMode.Multiple);
        }
        catch (Exception ex)
        {
            EndVoiceLab();
            Status("Voice Lab could not start: " + ex.Message);
        }
    }

    void EndVoiceLab()
    {
        if (labTimeout != null) labTimeout.Stop();
        labTimeout = null;
        var engine = labSpeech;
        labSpeech = null;
        var pane = voiceLab;
        voiceLab = null;
        if (engine != null)
        {
            try { engine.RecognizeAsyncCancel(); } catch (InvalidOperationException) { }
            engine.Dispose();
        }
        if (pane == null) return;
        Get<Grid>("WorkspaceLayout").Children.Remove(pane);
        for (int i = 0; i < labSiblings.Length; i++) labSiblings[i].IsEnabled = labEnabled[i];
        if (!closing)
        {
            poll.Start();
            Btn("StartVoiceLab").Focus();
        }
    }
}
}
