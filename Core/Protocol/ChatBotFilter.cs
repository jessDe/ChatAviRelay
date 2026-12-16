#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ChatAvi
{
    internal sealed class ChatBotFilter
    {
        public const string Defaults = "streamelements, nightbot, streamlabs, moobot, fossabot, sery_bot";
        private const string PermanentBlock = "HarDKitty_";

        private HashSet<string> logins = new(StringComparer.OrdinalIgnoreCase);
        private string[] bannedWords = { PermanentBlock };

        public ChatBotFilter() => Set(Defaults);

        public void Set(string list)
        {
            var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PermanentBlock };
            foreach (string entry in list.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string login = entry.TrimStart('@');
                if (login.Length > 0) next.Add(login);
            }
            logins = next;
        }

        public bool Ignores(string? login) =>
            !string.IsNullOrEmpty(login) && logins.Contains(login!.Trim().TrimStart('@'));

        public void SetBannedWords(string list)
        {
            // Publish a complete list at once. Editable filters can never remove the fixed block.
            var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PermanentBlock };
            foreach (string entry in list.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string word = CleanText(entry.Trim());
                if (word.Length > 0) words.Add(word);
            }
            bannedWords = words.ToArray();
        }

        public bool BlocksMessage(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string body = CleanText(text!);
            foreach (string term in bannedWords)
            {
                int start = 0;
                while (start <= body.Length - term.Length)
                {
                    int at = body.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
                    if (at < 0) break;
                    int end = at + term.Length;
                    // Match whole words, including @mentions, without banning a
                    // longer word that happens to contain the same letters.
                    if ((at == 0 || !WordChar(term[0]) || !WordChar(body[at - 1])) &&
                        (end == body.Length || !WordChar(term[term.Length - 1]) || !WordChar(body[end])))
                        return true;
                    start = at + 1;
                }
            }
            return false;
        }

        private static bool WordChar(char c) => c == '_' || char.IsLetterOrDigit(c);

        private static string CleanText(string text)
        {
            // Keep the common case allocation-free. Chat readers can split a
            // phrase across line breaks or include invisible word separators.
            StringBuilder? result = null;
            bool space = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool invisible = c is '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF';
                bool whitespace = char.IsWhiteSpace(c);
                if (invisible || (whitespace && (space || c != ' ')))
                    result ??= new StringBuilder(text.Length).Append(text, 0, i);
                if (invisible) continue;
                if (!whitespace || !space) result?.Append(whitespace ? ' ' : c);
                space = whitespace;
            }
            return result?.ToString() ?? text;
        }
    }
}
