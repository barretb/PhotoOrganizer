namespace PhotoOrganizer.Core;

public enum ProgressPhase
{
	Enumerating,
	ReadingMetadata,
	PlanningDestinations,
	MovingFiles,
	CollectingFileSizes,
	ComparingCandidates,
	ScanningDirectories,
}
