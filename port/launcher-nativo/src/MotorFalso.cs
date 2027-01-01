// Motor de mentira para os testes: mostra como foi chamado e sai com o codigo pedido em BB_TEST ou 139.
using System;
static class MotorFalso
{
    static int Main(string[] a)
    {
        foreach (var x in a) Console.WriteLine("arg " + x);
        foreach (System.Collections.DictionaryEntry v in Environment.GetEnvironmentVariables()) if (((string)v.Key).StartsWith("BB_")) Console.WriteLine("env " + v.Key + "=" + v.Value);
        Console.WriteLine("dir " + Environment.CurrentDirectory); Console.Error.WriteLine("Guest fault (signal 11) at guest offset 0x3febdd, address 0");
        if (a.Length > 0 && Array.IndexOf(a, "--timeout") < 0) System.Threading.Thread.Sleep(20000);
        return 139;
    }
}
