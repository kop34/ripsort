using System;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test")
        {
            SelfTest.Run();
            Console.WriteLine("Self-test passed.");
            return 0;
        }
        if (args.Length == 2 && args[0] == "--eval") return CaseEval.Run(args[1]);
        Console.Error.WriteLine("Usage: RipSort.Check --self-test | --eval <tests/cases folder>");
        return 2;
    }
}
