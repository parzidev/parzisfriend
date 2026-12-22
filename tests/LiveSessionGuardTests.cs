using System;
using ChefBot;
class LiveSessionGuardTests
{
    static void Check(bool ok) { if(!ok) throw new Exception("session guard assertion failed"); }
    static void Main()
    {
        string token="0123456789abcdef0123456789abcdef", error;
        Func<string,long,bool> valid=(text,now)=>LiveSessionGuard.Valid(text,token,now,out error);
        Check(LiveSessionGuard.ManifestToken("session:"+token)==token);
        foreach(string row in new[]{"until-win", "late.world", "session:", "session:"+token.ToUpperInvariant(), "session:"+token+" "})
            Check(LiveSessionGuard.ManifestToken(row)==null);
        Check(valid(token+"\n100\n",100));
        Check(valid(token+"\n100\n",108));
        Check(!valid(token+"\n100\n",109));
        Check(valid(token+"\n102\n",100));
        Check(!valid(token+"\n103\n",100));
        foreach(string text in new[]{null,"",token+"\n100", token+"\r\n100\r\n", token+"\n100\n\n",
            token+"\n+100\n",token+"\n 100\n",token+"\n100.0\n",token+"\n-1\n",
            token+"\n9999999999999999999999999\n",new string('a',32)+"\n100\n"}) Check(!valid(text,100));
        Check(!LiveSessionGuard.Valid(token+"\n100\n",null,100,out error));
        Console.WriteLine("PASS session guard: explicit token, exact format, match, expiry, future skew, malformed lease");
    }
}
