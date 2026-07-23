namespace PhotoOrganizer.Core;

public interface IMetadataReader
{
	MediaMetadata Read(string path, MediaCategory category);
}
