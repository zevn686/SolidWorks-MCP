namespace SolidWorksMcp;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 2 || args.Length % 2 != 0 || args[0] != "--workspace" || !Path.IsPathFullyQualified(args[1])
            || !Directory.Exists(args[1]) || File.GetAttributes(args[1]).HasFlag(FileAttributes.ReparsePoint))
        {
            Console.Error.WriteLine("Usage: SolidWorksMcp --workspace <existing absolute local directory>");
            return 2;
        }
        Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        for (int index = 2; index < args.Length; index += 2)
        {
            var variable = args[index] switch
            {
                "--templates" => "SW_MCP_GB_TEMPLATES",
                "--formats" => "SW_MCP_GB_FORMATS",
                "--toolbox" => "SW_MCP_TOOLBOX",
                "--pid" => "SW_MCP_PID",
                _ => null
            };
            if (variable == null) { Console.Error.WriteLine("Unknown option."); return 2; }
            Environment.SetEnvironmentVariable(variable, args[index + 1]);
        }
        var session = new SolidWorksSession(Path.GetFullPath(args[1]));
        new McpServer(session).Run(Console.In, Console.Out);
        return 0;
    }
}
