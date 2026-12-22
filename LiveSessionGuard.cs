using System;
using System.Globalization;

namespace ChefBot
{
    // Pure wire-format and lifetime checks, shared by startup and the active campaign.
    public static class LiveSessionGuard
    {
        public static bool Token(string value)
        {
            if(value == null || value.Length != 32) return false;
            foreach(char c in value) if(!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }
        public static string ManifestToken(string firstLine)
        {
            if(firstLine == null || !firstLine.StartsWith("session:", StringComparison.Ordinal)) return null;
            string token = firstLine.Substring(8);
            return Token(token) ? token : null;
        }
        public static bool Valid(string text, string token, long now, out string error)
        {
            error = "invalid session lease";
            if(!Token(token) || text == null) return false;
            string[] lines = text.Split('\n');
            if(lines.Length != 3 || lines[2] != "" || lines[0] != token) return false;
            if(lines[1].Length == 0) return false;
            foreach(char c in lines[1]) if(c < '0' || c > '9') return false;
            long stamp;
            if(!long.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out stamp)) return false;
            if(stamp > now && stamp - now > 2) { error = "session lease is in the future"; return false; }
            if(stamp <= now && now - stamp > 8) { error = "session lease expired"; return false; }
            error = null;
            return true;
        }
    }
}
