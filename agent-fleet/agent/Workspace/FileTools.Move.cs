namespace AgentFleet;

/// <summary>Moving and deleting, the parts of the file tools that take files away.</summary>
internal sealed partial class FileTools
{
    /// <summary>
    /// Moves or renames a file or folder. A file moved onto an existing folder lands inside it. An existing file is replaced only
    /// when overwrite is true; an existing folder is never replaced, and a folder never replaces anything. A source that names or
    /// holds a frozen test file is refused, so is a destination that would replace or create one, and so is the project folder
    /// itself. A destination folder that merely holds a frozen file (the project folder among them) may receive a file.
    /// </summary>
    public string MoveFile(string source, string destination, bool? overwrite)
    {
        // What the move takes away gets the covering check; the destination as given is checked exactly here, and again below once
        // the path the move writes is known.
        if ((storage.RefuseRemoval(source) ?? storage.RefuseChange(destination)) is { } refusal) return refusal;
        if (string.IsNullOrWhiteSpace(source))
        {
            return "Error: source must name the file or folder to move.";
        }

        string from = storage.Resolve(source);
        string to = storage.Resolve(destination);
        storage.Audit("move_file");
        using IDisposable held = storage.Enter();
        string shownFrom = storage.Show(source, from);
        if (IsProjectFolder(from))
        {
            return "Error: move_file does not move the project folder itself.";
        }

        bool isFile = storage.FileExists(from);
        if (!isFile && !storage.DirectoryExists(from))
        {
            return $"Error: not found{storage.Place}: {shownFrom}";
        }

        // A file moved onto a folder goes inside it, under its own name, and that path is resolved under the same rules.
        string givenTo = destination;
        if (isFile && storage.DirectoryExists(to))
        {
            string name = Path.GetFileName(from);
            string folder = string.IsNullOrWhiteSpace(destination) ? "" : destination.TrimEnd('/', '\\');
            givenTo = folder is "" or "." ? name : folder + "/" + name;
            to = storage.Resolve(givenTo);
        }

        string shownTo = storage.Show(givenTo, to);
        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            return $"Error: {shownFrom} is already at that path{storage.Place}; nothing was moved.";
        }

        // A rename that changes only the case of a name finds itself at the destination on a machine whose names ignore case. It is
        // moved without replacing anything, so the file can never be deleted as if it were the one in the way. Where names keep
        // their case, the other-case name is a different file or folder and gets the usual checks.
        bool caseOnly = storage.NamesIgnoreCase && string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        bool targetIsFile = !caseOnly && storage.FileExists(to);
        bool targetExists = !caseOnly && (targetIsFile || storage.DirectoryExists(to));
        if (targetExists && (!targetIsFile || !isFile))
        {
            return $"Error: {shownTo} already exists{storage.Place}, and move_file replaces only a file with a file. " +
                   "Move or delete what is there first.";
        }

        // The destination is checked at the exact path the move writes: a file may not replace or become a frozen file, and a
        // folder (which lands at a new path) may not bring one into being. The folder it lands in is not itself taken away.
        if ((isFile ? storage.RefuseChange(givenTo) : storage.RefuseRemoval(givenTo)) is { } destinationRefusal)
        {
            return destinationRefusal;
        }

        if (targetExists && overwrite != true)
        {
            return $"Error: {shownTo} already exists{storage.Place}. Pass overwrite true to replace it (files only).";
        }

        try
        {
            storage.Move(from, to, replaceFile: targetIsFile);
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return $"Error: could not move {shownFrom}{storage.Place}: {exception.Message}";
        }

        return $"Moved {shownFrom} to {shownTo}{storage.Place}.";
    }

    /// <summary>
    /// Deletes one file, or an empty folder. A folder with contents is refused: that is a bigger decision. A path that names or
    /// holds a frozen test file is refused, and so is the project folder itself.
    /// </summary>
    public string DeleteFile(string path)
    {
        if (storage.RefuseRemoval(path) is { } refusal) return refusal;
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Error: path must name the file or folder to delete.";
        }

        string target = storage.Resolve(path);
        storage.Audit("delete_file");
        using IDisposable held = storage.Enter();
        string shown = storage.Show(path, target);
        if (IsProjectFolder(target))
        {
            return "Error: delete_file does not delete the project folder itself.";
        }

        try
        {
            if (storage.FileExists(target))
            {
                storage.Delete(target, isDirectory: false);
                return $"Deleted {shown}{storage.Place}.";
            }

            if (storage.DirectoryExists(target))
            {
                if (storage.List(target) is not { } entries)
                {
                    return $"Error: directory cannot be read{storage.Place}: {shown}";
                }

                if (entries.Count > 0)
                {
                    return $"Error: {shown}{storage.Place} is a folder that is not empty. delete_file removes single files and empty folders only; " +
                           "delete the files inside it first, one by one, or leave the folder in place.";
                }

                storage.Delete(target, isDirectory: true);
                return $"Deleted the empty folder {shown}{storage.Place}.";
            }
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return $"Error: could not delete {shown}{storage.Place}: {exception.Message}";
        }

        return $"Error: not found{storage.Place}: {shown}";
    }

    // The project folder (the one a blank path names) is never moved or deleted as a whole.
    private bool IsProjectFolder(string resolved) => storage.Relative(storage.Resolve(null), resolved) is "" or ".";
}
