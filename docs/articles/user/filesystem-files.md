# Working with Files

Once a volume is [mounted](filesystem-mount.md), everything is the standard `System.IO`, and the paths are the ones under your mount point, `/mnt` in the snippets below.

## List a directory

`Directory.GetFiles` lists the files of a directory:

```csharp
foreach (string file in Directory.GetFiles("/mnt"))
{
    Console.WriteLine(file);
}
```

<!-- screenshot: console listing a few files under /mnt -->
![Files List](images/filesystem-files-list.png)

Search patterns work too, since this is the stock .NET enumeration code:

```csharp
string[] logs = Directory.GetFiles("/mnt", "*.txt");
```

`Directory.GetDirectories` lists the subdirectories the same way:

```csharp
foreach (string directory in Directory.GetDirectories("/mnt"))
{
    Console.WriteLine(directory);
}
```

<!-- screenshot: console listing files and directories under /mnt -->
![Directory Listing](images/filesystem-directory-listing.png)

## Read a file

`File.ReadAllText` reads a whole file as a string. A failing filesystem call throws the standard `System.IO` exception, as in Gen2, and you catch it as on any other .NET platform, so this loop prints every file under `/mnt` and reports a failed read instead of stopping the kernel:

```csharp
try
{
    foreach (string file in Directory.GetFiles("/mnt"))
    {
        string content = File.ReadAllText(file);

        Console.WriteLine("File name: " + file);
        Console.WriteLine("File size: " + content.Length);
        Console.WriteLine("Content: " + content);
    }
}
catch (Exception e)
{
    Console.WriteLine(e.ToString());
}
```

<!-- screenshot: console showing a file's name, size and content -->
![Read All Files](images/filesystem-read-all-files.png)

`File.ReadAllBytes` reads a file as bytes. The snippets from here on leave the `try`/`catch` out to stay short:

```csharp
Console.WriteLine(File.ReadAllText("/mnt/testing.txt"));

byte[] data = File.ReadAllBytes("/mnt/testing.txt");
Console.WriteLine("Read " + data.Length + " bytes");
```

<!-- screenshot: console printing the file content written in the previous step -->
![Read Specific File](images/filesystem-read-specific-file.png)

## Create and write files

`File.Create` creates an empty file, or empties an existing one, and hands back the stream it opened, which the `using` closes. `Directory.CreateDirectory` creates a directory along with every missing parent, in one call:

```csharp
using (FileStream stream = File.Create("/mnt/testing.txt"))
{
}

Directory.CreateDirectory("/mnt/documents/reports");
```

`File.WriteAllText` replaces a file's content, creating the file if it does not exist yet, and `File.WriteAllBytes` and `File.WriteAllLines` do the same with bytes and lines. `File.AppendAllText` adds to the end of the file instead, and creates it too when it is missing:

```csharp
File.WriteAllText("/mnt/testing.txt", "Learning how to use the Gen3 VFS!");
```

## Copy, move and delete

`File.Copy`, `File.Move`, `File.Delete` and `Directory.Delete` work as they do on any other .NET platform:

```csharp
File.Copy("/mnt/testing.txt", "/mnt/copy.txt");
File.Move("/mnt/copy.txt", "/mnt/renamed.txt");
File.Delete("/mnt/renamed.txt");

Directory.Delete("/mnt/documents", recursive: true);
```

Unlike Gen2, a `File.Move` within one mount is a real rename rather than a copy followed by a delete. A move onto an existing file throws `IOException` unless you pass `overwrite: true`, and the overwrite loses nothing if it stops halfway: the destination is moved aside as a backup and only deleted once the rename has landed. A move between two mounts is a copy followed by a delete, as on Linux, since a rename cannot cross from one volume to another.

Deleting a file that is still open does not fail. The VFS holds the delete back until the last handle on the file closes, and only then removes the entry: the FAT driver frees a file's clusters the moment its entry goes, so a handle still reading them would read whatever is written there next. This is also what makes `FileOptions.DeleteOnClose` work.

## Streams

The whole stream stack is available, with seeking, truncation (`SetLength`) and buffered text I/O:

```csharp
using (FileStream stream = new("/mnt/log.bin", FileMode.Create, FileAccess.ReadWrite))
{
    stream.Write(new byte[] { 1, 2, 3, 4 });
    stream.Seek(0, SeekOrigin.Begin);
    int first = stream.ReadByte();          // 1
}

using (StreamWriter writer = new("/mnt/notes.txt"))
{
    writer.WriteLine("first line");
    writer.WriteLine("second line");
}

using (StreamReader reader = new("/mnt/notes.txt"))
{
    string? line;
    while ((line = reader.ReadLine()) != null)
    {
        Console.WriteLine(line);
    }
}
```

<!-- screenshot: console printing the two lines read back through StreamReader -->
![Streams](images/filesystem-streams.png)

## Current directory and relative paths

The kernel keeps a current directory, which starts at `/`, so relative paths and `Path.GetFullPath` behave as on any Unix system:

```csharp
Directory.CreateDirectory("/mnt/work");
Directory.SetCurrentDirectory("/mnt/work");

File.WriteAllText("relative.txt", "resolved against the CWD");
Console.WriteLine(File.Exists("/mnt/work/relative.txt"));      // True
Console.WriteLine(Path.GetFullPath("sub/../file.txt"));        // /mnt/work/file.txt

Directory.SetCurrentDirectory("/");
```

## Temporary files

`/tmp` takes files even with nothing mounted. Cosmos keeps it in RAM, because `Path.GetTempPath()` points there and .NET puts temporary files of its own in it. On .NET 11, for example, `ExtractToDirectory` on a `ZipArchive` with `overwriteFiles: true` writes each file that replaces another one to `/tmp`, then moves it into place.

```csharp
string path = Path.GetTempFileName();         // an empty file, such as /tmp/tmpk3XbQ9.tmp
File.WriteAllText(path, "scratch data");
Console.WriteLine(File.ReadAllText(path));    // scratch data
File.Delete(path);
```

These files are gone at the next boot. Together they can fill half of the RAM, and a write past that fails with `IOException`, so delete the ones you no longer need.

`/tmp` is not in `VfsManager.Mounts` and cannot be unmounted. A volume you mount at `/tmp` takes its place until you unmount it. So does a volume mounted at `/`: .NET then uses the `/tmp` directory of that volume, which you have to create if it has none.

## Error handling

A failure throws the exception the `System.IO` documentation names for it, so you can catch exactly the case you expect:

| What went wrong | Exception |
|---|---|
| Opening a file that does not exist, in a directory that does | `FileNotFoundException` |
| Any path under a missing directory, or under a path nothing is mounted at, `/tmp` aside | `DirectoryNotFoundException` |
| Creating a file directly in the root, `/` | `IOException` (read-only file system) |
| Any write under a read-only mount: an ISO 9660 volume, or a mount made with `MountFlags.ReadOnly` | `IOException` (read-only file system) |
| Writing to `/tmp` once its files fill half of the RAM | `IOException` (no space left on device) |
| Deleting a directory that is not empty without `recursive: true` | `IOException` |
| `File.Copy` or `File.Move` onto an existing file without `overwrite: true` | `IOException` |

This holds with nothing mounted at all. `Directory.Exists("/")` is then `true` and enumerating `/` gives `/tmp` alone, and every path outside `/tmp` fails with one of the exceptions above rather than faulting the kernel.

## Summary

| Task | Call |
|---|---|
| List a directory | `Directory.GetFiles(path)`, `Directory.GetDirectories(path)` |
| Read a file | `File.ReadAllText(path)`, `File.ReadAllBytes(path)` |
| Create a file or a directory | `File.Create(path)`, `Directory.CreateDirectory(path)` |
| Write a file | `File.WriteAllText(path, text)`, `File.AppendAllText(path, text)` |
| Copy, move or delete | `File.Copy`, `File.Move`, `File.Delete`, `Directory.Delete` |
| Read and write through a stream | `FileStream`, `StreamReader`, `StreamWriter` |
| Change the current directory | `Directory.SetCurrentDirectory(path)` |
| Create a temporary file | `Path.GetTempFileName()` |
