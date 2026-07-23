using Spectre.Console.Cli;

namespace PhotoOrganizer.Cli;

public static class Program
{
	public static int Main(string[] args)
	{
		var app = new CommandApp<OrganizeCommand>();

		app.Configure(config =>
		{
			config.SetApplicationName("photoorganizer");
		});

		return app.Run(args);
	}
}
