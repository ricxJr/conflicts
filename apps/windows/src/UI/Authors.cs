using System;
using System.Collections.Generic;
using System.Linq;
using Conflictz.IO;

namespace Conflictz.UI
{
    /// <summary>Authorship in words.</summary>
    public static class Authors
    {
        public static string Ago(DateTime when)
        {
            int days = (int)(DateTime.Today - when.Date).TotalDays;
            if (days <= 0) return Strings.T("ago.today");
            if (days == 1) return Strings.T("ago.yesterday");
            if (days < 30) return Strings.T("ago.days", days);
            if (days < 60) return Strings.T("ago.month");
            if (days < 365) return Strings.T("ago.months", days / 30);
            return days < 730 ? Strings.T("ago.year") : Strings.T("ago.years", days / 365);
        }

        /// <summary>Between who and what in every text of this kind.</summary>
        public const string Separator = " · ";

        public static string Line(LineCommit c) => Strings.T("author.line", c.Author, Ago(c.When), c.Summary);

        /// <summary>One line for a whole change: who is behind it, and what for.</summary>
        public static string Summary(List<LineCommit> commits, bool removed)
        {
            if (commits.Count == 0) return null;
            var first = commits[0];
            if (removed) return Strings.T("author.removed", first.Author, Ago(first.When), first.Summary);
            var others = commits.Select(c => c.Author).Distinct().Skip(1).ToList();
            return others.Count == 0 ? Line(first) : Strings.T("author.more", first.Author, others.Count, string.Join(", ", others));
        }

        public static string Details(LineCommit c)
        {
            string text = Strings.T("author.tip", c.Author, c.Mail, c.When.ToString("dd/MM/yyyy HH:mm"), Ago(c.When), c.Summary, c.ShortSha);
            // Differs after a rebase, a cherry-pick or a patch applied for someone else.
            return c.Committer.Length > 0 && c.Committer != c.Author ? text + "\n" + Strings.T("author.committer", c.Committer) : text;
        }
    }
}
