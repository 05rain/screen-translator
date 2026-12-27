using System;
using System.Collections.Generic;
using System.Linq;

namespace ScreenTranslator.Core.Text
{
    public struct Box
    {
        public Box(double x, double y, double width, double height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public double X { get; }
        public double Y { get; }
        public double Width { get; }
        public double Height { get; }
        public double Right => X + Width;
        public double Bottom => Y + Height;

        public static Box Union(Box a, Box b)
        {
            var x = Math.Min(a.X, b.X);
            var y = Math.Min(a.Y, b.Y);
            return new Box(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
        }

        public Box Scale(double factor) => new Box(X * factor, Y * factor, Width * factor, Height * factor);

        public override string ToString() => $"({X:0},{Y:0} {Width:0}x{Height:0})";
    }

    public sealed class OcrWordBox
    {
        public OcrWordBox(string text, Box bounds)
        {
            Text = text;
            Bounds = bounds;
        }

        public string Text { get; }
        public Box Bounds { get; }
    }

    public sealed class OcrLineBox
    {
        public OcrLineBox(IReadOnlyList<OcrWordBox> words)
        {
            Words = words;
        }

        public IReadOnlyList<OcrWordBox> Words { get; }
    }

    public sealed class TextBlock
    {
        public TextBlock(string text, Box bounds, double lineHeight, int lineCount)
        {
            Text = text;
            Bounds = bounds;
            LineHeight = lineHeight;
            LineCount = lineCount;
        }

        public string Text { get; }
        public Box Bounds { get; }
        public double LineHeight { get; }
        public int LineCount { get; }
        /// <summary>Null when the block is not translated (numbers only, already in the target language...).</summary>
        public string Translation { get; set; }

        public override string ToString() => $"{Bounds} \"{Text}\" => \"{Translation}\"";
    }

    /// <summary>
    /// Turns OCR lines into translation units: lines are split at wide gaps (toolbar items, table columns)
    /// and consecutive wrapped lines of one paragraph are merged back together.
    /// </summary>
    public static class TextLayout
    {
        private sealed class Segment
        {
            public string Text;
            public Box Bounds;
            public int Words;
        }

        public static List<TextBlock> BuildBlocks(IEnumerable<OcrLineBox> lines, bool withoutSpaces)
        {
            var segments = new List<Segment>();
            foreach (var line in lines)
                segments.AddRange(SplitLine(line, withoutSpaces));

            segments = segments.OrderBy(s => s.Bounds.Y).ThenBy(s => s.Bounds.X).ToList();

            var blocks = new List<List<Segment>>();
            foreach (var seg in segments)
            {
                List<Segment> target = null;
                foreach (var block in blocks)
                {
                    if (CanAppend(block[block.Count - 1], seg, withoutSpaces)) { target = block; break; }
                }
                if (target == null) blocks.Add(new List<Segment> { seg });
                else target.Add(seg);
            }

            return blocks.Select(b =>
            {
                var bounds = b.Select(s => s.Bounds).Aggregate(Box.Union);
                var text = TextTools.JoinLines(b.Select(s => s.Text), withoutSpaces);
                var lineHeight = b.Average(s => s.Bounds.Height);
                return new TextBlock(text, bounds, lineHeight, b.Count);
            }).Where(b => b.Text.Length > 0).ToList();
        }

        private static IEnumerable<Segment> SplitLine(OcrLineBox line, bool withoutSpaces)
        {
            var words = line.Words.Where(w => !string.IsNullOrWhiteSpace(w.Text)).OrderBy(w => w.Bounds.X).ToList();
            if (words.Count == 0) yield break;

            var height = words.Max(w => w.Bounds.Height);
            var current = new List<OcrWordBox> { words[0] };
            for (var i = 1; i < words.Count; i++)
            {
                var gap = words[i].Bounds.X - words[i - 1].Bounds.Right;
                if (gap > height * 1.2)
                {
                    yield return MakeSegment(current, withoutSpaces);
                    current = new List<OcrWordBox>();
                }
                current.Add(words[i]);
            }
            yield return MakeSegment(current, withoutSpaces);
        }

        private static Segment MakeSegment(List<OcrWordBox> words, bool withoutSpaces)
        {
            var text = TextTools.CleanOcrText(string.Join(withoutSpaces ? string.Empty : " ", words.Select(w => w.Text)));
            return new Segment
            {
                Text = text,
                Bounds = words.Select(w => w.Bounds).Aggregate(Box.Union),
                Words = withoutSpaces ? text.Length / 4 + 1 : words.Count,
            };
        }

        private static bool CanAppend(Segment prev, Segment next, bool withoutSpaces)
        {
            var h = Math.Max(prev.Bounds.Height, next.Bounds.Height);
            var ratio = prev.Bounds.Height / Math.Max(1, next.Bounds.Height);
            if (ratio < 0.7 || ratio > 1.45) return false;

            var gap = next.Bounds.Y - prev.Bounds.Bottom;
            if (gap < -h * 0.3 || gap > h * 0.85) return false;

            // Wrapped lines of a paragraph start at (nearly) the same x and overlap horizontally.
            if (Math.Abs(next.Bounds.X - prev.Bounds.X) > h * 1.5) return false;
            if (next.Bounds.X > prev.Bounds.Right || prev.Bounds.X > next.Bounds.Right) return false;

            if (!withoutSpaces && next.Text.Length > 0 && char.IsLower(next.Text[0])) return true;

            // A short previous line, or one ending a sentence, is a heading/list item, not a wrapped line.
            var prevIsLong = prev.Words >= 4 && prev.Bounds.Width >= next.Bounds.Width * 0.8;
            if (!prevIsLong) return false;
            var last = prev.Text.Length > 0 ? prev.Text[prev.Text.Length - 1] : ' ';
            if (!withoutSpaces && (last == '.' || last == '!' || last == '?' || last == ':')) return next.Bounds.Width >= prev.Bounds.Width * 0.6 && char.IsUpper(next.Text[0]) && prev.Words >= 6;
            return true;
        }
    }
}
