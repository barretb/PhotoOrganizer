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
			config.AddCommand<UndoCommand>("undo")
				.WithDescription("Reverse a previous run using its manifest file.");
		});

		// Spectre returns -1 for parsing and validation errors.
		var exitCode = app.Run(args);
		return exitCode < 0 ? 1 : exitCode;
	}
}
