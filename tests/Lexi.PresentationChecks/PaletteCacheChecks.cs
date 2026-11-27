using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Lexi;
using Lexi.Core;

internal static partial class Program
{
    private static void CheckPaletteAndSavedView(App app, MainWindow main, SettingsWindow settings)
    {
        void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
        var pink = ((SolidColorBrush)app.FindResource("Accent")).Color;
        Check(new[] {"Selection", "AccentSoft", "AccentSurface", "AccentBorder"}.All(k => ((SolidColorBrush)app.FindResource(k)).Color == pink),
            "selection, translucent cards and borders all derive from the same pale pink");
        var save = Contents(settings).OfType<Button>().Single(b => b.Content as string == "保存");
        Check(save.Background is SolidColorBrush fill && fill.Color == pink && save.Foreground is SolidColorBrush ink && Contrast(ink.Color, pink) >= 7 &&
            ((Border)main.FindName("QuickReadCard")).Background == app.FindResource("AccentSoft"),
            "primary save button uses brand pink with dark text and overview reuses the shared tint");
        using (var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Lexi;component/Assets/Lexi.ico")).Stream)
        {
            var decoded = new System.Windows.Media.Imaging.IconBitmapDecoder(stream, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var bitmap = new System.Windows.Media.Imaging.FormatConvertedBitmap(decoded.Frames.MaxBy(f=>f.PixelWidth)!, PixelFormats.Bgra32, null, 0);
            var bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4]; bitmap.CopyPixels(bytes, bitmap.PixelWidth*4, 0);
            bool Pixel(int x,int y,Color color) { var i=(y*bitmap.PixelWidth+x)*4; return bytes[i]==color.B && bytes[i+1]==color.G && bytes[i+2]==color.R && bytes[i+3]==255; }
            Check(bitmap.PixelWidth==256 && Pixel(32,128,Colors.Black) && Pixel(8,128,pink),
                "packaged application and tray logo have a pure-black interior and the exact shared pink outline");
        }
        var logoSurface = Contents((DependencyObject)((Button)main.FindName("HistoryHomeButton")).Content).OfType<Border>().Single();
        Check(((SolidColorBrush)logoSurface.Background).Color == Colors.Black && logoSurface.BorderBrush == app.FindResource("Accent") && logoSurface.BorderThickness == new Thickness(1),
            "in-window logo shares the pure-black fill and pink rounded border");
        var actions = (Panel)main.FindName("SearchActions");
        var upper = new[] {(Button)main.FindName("SettingsButton"), (Button)main.FindName("CloseButton")};
        var lower = actions.Children.OfType<Button>().ToArray();
        foreach (var width in new[] {558,718,1078})
        {
            Measure((FrameworkElement)main.Content, width, 618);
            Check(lower.Length == 1 && Math.Abs(upper[1].TranslatePoint(new Point(16,16),main).X -
                lower[0].TranslatePoint(new Point(16,16),main).X) < 0.1, $"remaining right-column controls stay aligned without duplicate progress at {width} DIP");
        }
        main.ShowHistory(); main.ResetWordForms();
        var model = new LookupModel("codex","previous-model");
        var sense = new AiSense("noun","A stored definition.","保存的释义", "", "Stored example.", "保存的例句。", [], Gloss:"保存的释义", CoreMeaning:true);
        var entry = new AiEntry("fixture",true,[sense],"","unverified","/fɪk/",[],"保存的语源");
        var answer = new ModelAnswer(model,ModelPhase.Complete,entry);
        var saved = new SavedDictionary("fixture",[],[new("fixture",[new("s","复数",["fixtures"])],"Saved source","")],[],[],null,null,
            new([answer],SenseMerging.Group([answer])),new("/fɪk/"," AI","previous model","previous model",false),true,false,DateTimeOffset.UtcNow);
        var progress=(QueryProgressView)main.FindName("QueryProgress");
        var request=progress.Begin(QueryProgressState.Dictionary(true,true));
        main.RenderSavedDictionary(saved,request,new LookupTiming());
        Check(((Run)main.FindName("Phonetic")).Text=="/fɪk/" && ((TextBox)main.FindName("QuickReadText")).Text=="保存的释义" &&
            Contents((Panel)main.FindName("FormsPanel")).OfType<Run>().Any(r=>r.Text=="fixtures") &&
            ((FrameworkElement)main.FindName("EtymologyButton")).Visibility==Visibility.Visible,
            "restoring a saved view rebuilds IPA, TLDR, word forms and etymology without provider work");
        main.LoadPronunciationAsync("fixture", CancellationToken.None, false, allowNetwork: false).GetAwaiter().GetResult();
        main.LoadPronunciationAsync("fixture", CancellationToken.None, false, allowNetwork: false).GetAwaiter().GetResult();
        var alternate = answer with {Entry = entry with {Phonetic = "/nuː/"}};
        main.RenderAnswers(new([alternate],SenseMerging.Group([alternate])),null);
        Check(((Run)main.FindName("Phonetic")).Text=="/nuː/" && ((Run)main.FindName("PhoneticLabel")).Text.Contains("AI"),
            "repeated cache reads never promote model IPA to dictionary provenance or require a local hit");
        Check(progress.Current is {Busy:false} && ((TextBlock)main.FindName("LookupStatus")).Text.Contains("缓存"),
            "restored query is immediately stable and explicitly marked as cached");
        var other = sense with { Chinese = "另一种释义", English = "An alternate definition." };
        foreach (var (query, englishFirst) in new[] { ("对抗性", true), ("adversarial", false) })
        {
            ModelAnswer[] models = [
                answer with { Entry = entry with { Word = query } },
                new(new("claude", "fixture"), ModelPhase.Complete, entry with { Word = query, Senses = [other] })
            ];
            var groups = SenseMerging.Group(models, new("fixture", [new("m0s0", "m1s0", "equivalent", 1)]));
            main.RenderSavedDictionary(saved with { Query = query, Result = new(models, groups) }, request, new LookupTiming());
            var panel = (Panel)main.FindName("AiPanel");
            Contents(panel, true).OfType<ToggleButton>().Single(t => t.Tag is string key && key.EndsWith(":alternatives")).IsChecked = true;
            var definitions = Contents(panel, true).OfType<TextBox>().Select(t => (t.Text, t.FontSize))
                .Where(t => t.Text == sense.Chinese || t.Text == sense.English || t.Text == other.Chinese || t.Text == other.English);
            var expected = new[] { sense, other }.SelectMany(s => new[] {
                (englishFirst ? s.English : s.Chinese, 20d), (englishFirst ? s.Chinese : s.English, 18d)
            });
            Check(definitions.SequenceEqual(expected), $"restored {query} puts the target language first in both the sense and its alternative");
        }
        main.ShowHistory();
    }
}
