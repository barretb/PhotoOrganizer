namespace PhotoOrganizer.Core;

public static class ParallelismDefaults
{
	public static ParallelOptions Build(int? maxDegreeOfParallelism, CancellationToken cancellationToken)
	{
		return new ParallelOptions
		{
			MaxDegreeOfParallelism = maxDegreeOfParallelism ?? Environment.ProcessorCount,
			CancellationToken = cancellationToken,
		};
	}
}
