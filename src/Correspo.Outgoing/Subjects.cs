using System.Text.RegularExpressions;

namespace Correspo.Outgoing;

static class Subjects
{
    /// <summary>
    /// Leading reply and forward marks in the languages mail programs write them in, with optional counters such as "Re[2]:".
    /// Single letters ("R:", "I:") and "Ref:" are left alone because they are more often part of a real subject.
    /// </summary>
    static readonly Regex Marks = new("""
        ^([\s\p{Cf}]*
          (re|fwd?|aw|wg|sv|vs|vb|vl|antw|doorst|rv|res|enc|tr|rif|odp|pd|ynt|ilt|atb
          |ال?رد|رد[\u064B-\u0652]*|رد\s+على|[إا]عادة\s+(توجيه|[إا]رسال)|توجيه|تحويل
          |השב|הועבר|回复|回覆|答复|转发|轉寄|轉寄|返信|転送)
          \s*(\[\d{1,4}\]|\(\d{1,4}\)|\^\d{1,4})?[\s\p{Cf}]*[:：])+
        \s*
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking);
    static readonly Regex Breaks = new(@"[\r\n\t\u0085\u2028\u2029]+", RegexOptions.NonBacktracking);

    public static string For(ComposeMode mode, string subject) => mode == ComposeMode.Resend ? Breaks.Replace(subject, " ") :
        (mode == ComposeMode.Forward ? "FW: " : "RE: ") + Marks.Replace(Breaks.Replace(subject, " "), "");
}
