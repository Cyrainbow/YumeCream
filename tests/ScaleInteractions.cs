using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AnimeDesk;

internal sealed partial class Shell
{
    partial void VerifyScaleInteractions(TextWriter log)
    {
        static void Check(bool condition, string failure)
        {
            if (!condition) throw new InvalidDataException(failure);
        }

        static IEnumerable<T> Controls<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T control) yield return control;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var child in Controls<T>(VisualTreeHelper.GetChild(root, i)))
                    yield return child;
        }

        static string Name(Button button) => AutomationProperties.GetName(button);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static Button ButtonAt(DependencyObject root, string name) => Controls<Button>(root).Single(button => Name(button) == name);

        var bounds = new Size(1232, 760);
        void Arrange()
        {
            stage.Measure(bounds);
            stage.Arrange(new Rect(bounds));
            stage.UpdateLayout();
        }

        void Measure(string name, Action action)
        {
            var watch = Stopwatch.StartNew();
            action();
            log.WriteLine($"Interaction {name} ms={watch.Elapsed.TotalMilliseconds:F2}");
        }

        ScrollViewer Scroll() => (ScrollViewer)pageHost.Content;
        Button[] Cards() => Controls<Button>(Scroll()).Where(button => Name(button).Contains("  ·  第 ", StringComparison.Ordinal)).ToArray();
        Button[] HistoryRows() => Controls<Button>(Scroll()).Where(button => Name(button) == "番剧详情").ToArray();
        TextBox SearchBox() => Controls<TextBox>(Scroll()).Single();

        void Search(string text, Func<bool> completed)
        {
            var box = SearchBox();
            Check(box.IsLoaded, "search control did not load in the hidden WPF host");
            box.Text = text;
            var frame = new DispatcherFrame();
            var watch = Stopwatch.StartNew();
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, Dispatcher){Interval = TimeSpan.FromMilliseconds(20)};
            // Wait for the application's debounce and render queue on the STA thread.
            timer.Tick += (_, _) =>
            {
                if (completed() || watch.Elapsed > TimeSpan.FromSeconds(3)) frame.Continue = false;
            };
            if (!completed())
            {
                timer.Start();
                try { Dispatcher.PushFrame(frame); }
                finally { timer.Stop(); }
            }
            Arrange();
            Check(completed(), $"search did not finish for '{text}'");
        }

        const int PopupWindowStyle = unchecked((int)0x80000000);
        using var host = new HwndSource(new HwndSourceParameters("AnimeDesk scale interactions")
        {
            Width = (int)bounds.Width,
            Height = (int)bounds.Height,
            WindowStyle = PopupWindowStyle
        });
        var first = state.Seasons[0];
        var second = state.Seasons[1];
        var firstBefore = (first.Series, first.Name, first.Number, first.Favorite);
        var secondBefore = (second.Series, second.Name, second.Number, second.Favorite);
        var priorPrefs = (pref.Group, pref.Sort, collection);
        // A hidden HWND supplies Loaded and DispatcherTimer events without showing the shell.
        Content = null;
        try
        {
            host.RootVisual = stage;
            pref.Group = false;
            pref.Sort = "最近添加";
            Navigate(Library);
            Arrange();
            Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);

            var initialCards = Cards();
            Check(initialCards.Length > 0 && initialCards.Length < state.Seasons.Count, "shelf should render only the first page");
            var scroll = Scroll();
            var originalExtent = scroll.ScrollableHeight;
            Measure("ShelfMore", () =>
            {
                for (int i = 0; i < 3; i++)
                {
                    var more = ButtonAt(scroll, "显示更多");
                    Check(more.Visibility == Visibility.Visible, "next shelf page is unavailable");
                    scroll.ScrollToEnd();
                    Arrange();
                    Click(more);
                    Arrange();
                }
            });
            var expandedCards = Cards();
            Check(expandedCards.Length > initialCards.Length * 2 &&
                initialCards.SequenceEqual(expandedCards.Take(initialCards.Length)), "shelf pagination should append to existing cards");
            var lateCard = expandedCards[^2];
            var lateLabel = Name(lateCard);
            scroll.ScrollToEnd();
            Arrange();
            var expectedOffset = scroll.VerticalOffset;
            Click(railItems[Library].button);
            Arrange();
            Check(Scroll()==scroll && Math.Abs(scroll.VerticalOffset-expectedOffset)<1, "reselecting library moved or rebuilt the shelf");
            var cardY = lateCard.TranslatePoint(new Point(0, lateCard.ActualHeight / 2), scroll).Y;
            Check(expectedOffset > originalExtent && cardY >= 0 && cardY <= scroll.ViewportHeight, "late shelf card is not within the scrolled viewport");
            Measure("ShelfDetailReturn", () =>
            {
                Click(lateCard);
                Arrange();
                Check(detail != null && lateLabel == SeasonLabel(detail), "shelf opened a different season");
                Click(ButtonAt(captionLayer, "返回"));
                Arrange();
                Check(detail == null && Math.Abs(Scroll().VerticalOffset - expectedOffset) < 2 &&
                    Cards().Any(button => Name(button) == lateLabel), "return from detail lost the expanded page or scroll offset");
            });
            log.WriteLine($"Shelf cards {initialCards.Length}→{expandedCards.Length} restoredOffset={Scroll().VerticalOffset:F1}");

            Navigate("历史");
            Arrange();
            var initialRows = HistoryRows();
            Check(initialRows.Length == 40, "history initially shows 40 rows");
            var older = ButtonAt(Scroll(), "更早的记录");
            Measure("HistoryMore", () =>
            {
                Click(older);
                Arrange();
                var expandedRows = HistoryRows();
                Check(expandedRows.Length == 80 && initialRows.SequenceEqual(expandedRows.Take(40)) &&
                    ReferenceEquals(older, ButtonAt(Scroll(), "更早的记录")), "history next page recreated existing rows or the paging button");
            });
            log.WriteLine($"History rows {initialRows.Length}→{HistoryRows().Length}");

            const string shared = "同名跨季收藏验证";
            first.Series = second.Series = shared;
            first.Name = shared + " 春季特别剪辑";
            second.Name = shared + " 秋季纪念选集";
            first.Number = 1;
            second.Number = 2;
            first.Favorite = second.Favorite = true;
            pref.Group = true;
            collection = "";
            Navigate("收藏");
            Arrange();
            Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            log.WriteLine("Search interaction timings include the text debounce.");
            Measure("FavoriteSearch", () => Search(shared, () => Cards().Length == 1 && Name(Cards()[0]) == SeasonLabel(first)));
            Measure("FavoriteSeasonSwitch", () =>
            {
                Click(Cards().Single());
                Arrange();
                Click(ButtonAt(Scroll(), "取消收藏"));
                Arrange();
                Check(!first.Favorite && second.Favorite, "unfavoriting one season affected another season of the same title");
                Click(ButtonAt(captionLayer, "返回"));
                Arrange();
                Check(SearchBox().Text == shared && Name(Cards().Single()) == SeasonLabel(second), "return did not retain the favorite search and remaining season");
            });
            Measure("FavoriteSearchRestore", () =>
            {
                Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
                Search("没有对应的片名abcxyz", () => Cards().Length == 0);
                Search(shared, () => Cards().Length == 1 && Name(Cards()[0]) == SeasonLabel(second));
            });

            Navigate("历史");
            Arrange();
            Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            Measure("HistorySearchReturn", () =>
            {
                Search(second.Name, () => HistoryRows().Length == 1);
                Click(HistoryRows().Single());
                Arrange();
                Check(ReferenceEquals(detail, second), "history search opened the wrong season");
                Click(ButtonAt(captionLayer, "返回"));
                Arrange();
                Check(SearchBox().Text == second.Name && HistoryRows().Length == 1, "history query was lost on return");
            });
            // The main benchmark uses empty posters. Separately load real local
            // JPEG files so WPF must run the codec, not the text-placeholder path.
            var sample = state.Seasons.Take(100).ToArray();
            var initialCovers = sample.Select(s => s.Cover).ToArray();
            var directory = Path.Combine(profile.Root, "test-covers");
            Directory.CreateDirectory(directory);
            var pixels = new byte[600 * 900 * 3];
            for (int y = 0; y < 900; y++)
                for (int x = 0; x < 600; x++)
                {
                    int p = (y * 600 + x) * 3;
                    pixels[p] = (byte)(190 - y / 9);
                    pixels[p+1] = (byte)(125 + x / 6);
                    pixels[p+2] = (byte)(65 + y / 8);
                }
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(600,900,96,96,PixelFormats.Bgr24,null,pixels,1800)));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            var jpg = stream.ToArray();
            try
            {
                for (int i=0; i<sample.Length; i++)
                {
                    sample[i].Cover=Path.Combine("test-covers",i+".jpg");
                    File.WriteAllBytes(Path.Combine(profile.Root,sample[i].Cover),jpg);
                }
                pref.Group=false;
                int Loaded() => Controls<SoftBorder>(Scroll()).Count(b=>b.Background is ImageBrush);
                Measure("CoverShelfFirst",()=>{Navigate(Library);Arrange();});
                Check(Loaded()==25,"first 25 local posters decoded");
                Measure("CoverShelfExpand",()=>{
                    for(int i=0;i<3;i++){Click(ButtonAt(Scroll(),"显示更多"));Arrange();}
                    Scroll().ScrollToEnd();Arrange();
                });
                Check(Loaded()==100 && Scroll().VerticalOffset>0,"scrolled 100 real local posters");
                using var process=Process.GetCurrentProcess();
                log.WriteLine($"Local JPEGs=100 600x900, workingSetMiB={process.WorkingSet64/1048576d:F1}");
            }
            finally
            {
                for (int i=0;i<sample.Length;i++)sample[i].Cover=initialCovers[i];
            }
            log.WriteLine("PASS INTERACTIONS");
        }
        finally
        {
            (first.Series, first.Name, first.Number, first.Favorite) = firstBefore;
            (second.Series, second.Name, second.Number, second.Favorite) = secondBefore;
            (pref.Group, pref.Sort, collection) = priorPrefs;
            Save();
            host.RootVisual = null;
            Content = stage;
        }
    }
}
