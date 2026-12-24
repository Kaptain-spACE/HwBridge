using System.Globalization;
using System.Text;

namespace HwBridge;

/// <summary>
/// Namen von Programmen, Geräten und Treibern bestimmen Fremde, und die KI liest sie mit. Hier verlieren
/// sie unsichtbare Zeichen, Zeilenumbrüche und Überlänge, damit sich darin weniger verstecken lässt.
/// Das ist eine Erschwernis, keine Sperre: Ein kurzer Satz als Programmname kommt weiterhin durch.
/// </summary>
internal static class Fremdtext
{
    public const int Name = 120;
    public const int Pfad = 400;
    public const int Meldung = 300;

    public static string Saeubern(string text, int hoechstens = Name)
    {
        var sauber = new StringBuilder(Math.Min(text.Length, hoechstens + 2));
        var leerzeichen = false;
        foreach (var zeichen in text.EnumerateRunes())
        {
            switch (Rune.GetUnicodeCategory(zeichen))
            {
                // Unsichtbares: Richtungswechsel, Nullbreiten, Tag-Zeichen. Auch der Ersatz für kaputte Zeichen.
                case UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned:
                    continue;
                case UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                    or UnicodeCategory.SpaceSeparator:
                    leerzeichen = sauber.Length > 0;
                    continue;
            }

            var laenge = zeichen.Utf16SequenceLength + (leerzeichen ? 1 : 0);
            if (sauber.Length + laenge > hoechstens)
            {
                // Sichtbar gekürzt, damit niemand den Rest für vollständig hält.
                while (sauber.Length > hoechstens - 1) sauber.Length -= char.IsLowSurrogate(sauber[^1]) ? 2 : 1;
                return sauber.Append('…').ToString();
            }
            if (leerzeichen) sauber.Append(' ');
            leerzeichen = false;
            sauber.Append(zeichen);
        }
        return sauber.ToString();
    }
}
