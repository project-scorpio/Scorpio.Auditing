public class BuildContext
{
    public BuildContext(ICakeContext context)
    {
        Context = context;
        Environment = new BuildEnvironment(context);
        Version = new BuildVersion(this);
        Solutions = Context.GetFiles("./**/*.sln");
        SourceProjects = Context.GetFiles("./src/**/*.csproj");
        TestProjects = Context.GetFiles("./test/**/*.csproj");
        ArtifactsPath = Context.Directory("./artifacts");
        TestResultsPath = Context.Directory("./TestResults");
        CoverageReportsPath = Context.Directory("./.coverreports");
    }

    public ICakeContext Context { get; }

    public BuildVersion Version { get; }

    public BuildEnvironment Environment { get; }

    public FilePathCollection Solutions { get; }

    public FilePathCollection SourceProjects { get; }

    public FilePathCollection TestProjects { get; }

    public DirectoryPath ArtifactsPath { get; }

    public DirectoryPath TestResultsPath { get; }

    public DirectoryPath CoverageReportsPath { get; }
}

public class BuildEnvironment
{
    private readonly ICakeContext _context;
    private readonly BuildSystem _buildSystem;
    private readonly IAppVeyorProvider _appVeyor;

    public BuildEnvironment(ICakeContext context)
    {
        _context = context;
        _buildSystem = context.BuildSystem();
        _appVeyor = _buildSystem.AppVeyor;
    }

    public bool IsLocalBuild => _buildSystem.IsLocalBuild;

    public bool IsRunningOnAppVeyor => _buildSystem.IsRunningOnAppVeyor;

    public string Configuration => _context.Argument("configuration", IsLocalBuild ? "Debug" : "Release");

    public bool IsRelease => IsRunningOnAppVeyor && _appVeyor.Environment.Repository.Tag.IsTag;

    public bool IsPullRequest => _appVeyor.Environment.PullRequest.IsPullRequest;

    public int PullRequestKey => _appVeyor.Environment.PullRequest.Number;

    public string Branch => _appVeyor.Environment.Repository.Branch ?? string.Empty;

    public bool IsDaily => IsRunningOnAppVeyor && string.Equals(Branch, "dev", StringComparison.OrdinalIgnoreCase);

    // Pull requests never publish packages, including PRs targeting the dev branch.
    public bool IsPublish => !IsPullRequest && (IsRelease || IsDaily);

    public int BuildNumber => IsRunningOnAppVeyor ? _appVeyor.Environment.Build.Number : Util.CreateStamp();

    public IAppVeyorProvider AppVeyor => _appVeyor;

    public BuildSystem BuildSystem => _buildSystem;
}
