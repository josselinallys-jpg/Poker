using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using Poker.Protocol;

namespace Poker.Launcher;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<TableRow> _tables = new();
    private readonly List<Process> _sessionProcesses = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private string _pendingPayload = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        TablesList.ItemsSource = _tables;
    }

    private void StartLocalServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortBox.Text, out var port))
        {
            ConnectionStatusText.Text = "Le port doit être un nombre.";
            return;
        }

        string repoRoot;
        try
        {
            repoRoot = FindRepoRoot();
        }
        catch (InvalidOperationException exception)
        {
            ConnectionStatusText.Text = exception.Message;
            return;
        }

        ConnectionStatusText.Text = "Compilation et démarrage du serveur...";
        _sessionProcesses.Add(LaunchProject(repoRoot, "Poker.Server", $"--port {port}", hidden: true));
        HostBox.Text = "127.0.0.1";
        ConnectionStatusText.Text = $"Serveur local démarré sur le port {port}.";
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortBox.Text, out var port))
        {
            ConnectionStatusText.Text = "Le port doit être un nombre.";
            return;
        }

        try
        {
            _client?.Dispose();
            _client = new TcpClient();
            await _client.ConnectAsync(HostBox.Text.Trim(), port);
            _stream = _client.GetStream();
            ConnectionStatusText.Text = "Connecté au lobby.";
            _ = ReceiveLoopAsync(_stream);
            await SendAsync(new ClientMessage { Type = ClientMessageType.ListTables });
        }
        catch (Exception exception)
        {
            ConnectionStatusText.Text = $"Connexion impossible : {exception.Message}";
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_stream is null)
        {
            ConnectionStatusText.Text = "Connecte-toi d'abord au serveur.";
            return;
        }

        await SendAsync(new ClientMessage { Type = ClientMessageType.ListTables });
    }

    private async void CreateTableButton_Click(object sender, RoutedEventArgs e)
    {
        if (_stream is null)
        {
            CreateStatusText.Text = "Connecte-toi d'abord au serveur.";
            return;
        }

        if (!int.TryParse(MaxSeatsBox.Text, out var maxSeats) || maxSeats < 2 ||
            !int.TryParse(SmallBlindBox.Text, out var smallBlind) || smallBlind <= 0)
        {
            CreateStatusText.Text = "Vérifie les champs (au moins 2 sièges, blindes > 0).";
            return;
        }

        await SendAsync(new ClientMessage
        {
            Type = ClientMessageType.CreateTable,
            MaxSeats = maxSeats,
            SmallBlind = smallBlind
        });
        CreateStatusText.Text = "Table créée.";
    }

    private void JoinButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(JoinNameBox.Text))
        {
            JoinStatusText.Text = "Entre un nom de joueur.";
            return;
        }

        if (TablesList.SelectedItem is not TableRow selected)
        {
            JoinStatusText.Text = "Sélectionne une table dans la liste.";
            return;
        }

        if (selected.HumanCount >= selected.MaxSeats)
        {
            JoinStatusText.Text = "Cette table est déjà pleine de joueurs humains.";
            return;
        }

        string repoRoot;
        try
        {
            repoRoot = FindRepoRoot();
        }
        catch (InvalidOperationException exception)
        {
            JoinStatusText.Text = exception.Message;
            return;
        }

        LaunchProject(repoRoot, "Poker.DesktopClient", $"{JoinNameBox.Text.Trim()} {HostBox.Text.Trim()} {PortBox.Text.Trim()} {selected.TableId}", hidden: false);
        JoinStatusText.Text = $"Client lancé pour {JoinNameBox.Text.Trim()} sur {selected.TableId}.";
    }

    private async Task ReceiveLoopAsync(NetworkStream stream)
    {
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (bytesRead == 0)
                {
                    break;
                }

                _pendingPayload += Encoding.UTF8.GetString(buffer, 0, bytesRead);
                var lines = _pendingPayload.Split('\n');
                _pendingPayload = lines[^1];
                foreach (var line in lines[..^1].Where(line => !string.IsNullOrWhiteSpace(line)))
                {
                    var message = ProtocolSerializer.Deserialize<ServerMessage>(line.Trim());
                    if (message is not null)
                    {
                        Dispatcher.Invoke(() => HandleMessage(message));
                    }
                }
            }
        }
        catch (Exception exception)
        {
            Dispatcher.Invoke(() => ConnectionStatusText.Text = $"Connexion perdue : {exception.Message}");
        }
    }

    private void HandleMessage(ServerMessage message)
    {
        if (!string.IsNullOrWhiteSpace(message.Error))
        {
            ConnectionStatusText.Text = message.Error;
        }

        if (message.Type == ServerMessageType.TableList && message.Tables is not null)
        {
            _tables.Clear();
            foreach (var summary in message.Tables)
            {
                _tables.Add(new TableRow(summary));
            }
        }
    }

    private async Task SendAsync(ClientMessage message)
    {
        if (_stream is null)
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(ProtocolSerializer.Serialize(message) + "\n");
        await _stream.WriteAsync(bytes);
    }

    private static readonly HashSet<string> BuiltProjects = new(StringComparer.OrdinalIgnoreCase);

    private static Process LaunchProject(string repoRoot, string projectName, string projectArgs, bool hidden)
    {
        var projectDirectory = Path.Combine(repoRoot, "src", projectName);
        var csprojPath = Path.Combine(projectDirectory, $"{projectName}.csproj");

        // Running 'dotnet run' for several instances of the same project at once makes them race on the
        // same build output and only one ever survives. Build once, then launch every instance from the exe.
        if (BuiltProjects.Add(projectName))
        {
            using var build = Process.Start(new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"build \"{csprojPath}\" -c Debug",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            build?.WaitForExit();
        }

        var exePath = FindBuiltExe(projectDirectory, projectName);
        return Process.Start(new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = projectArgs,
            UseShellExecute = !hidden,
            CreateNoWindow = hidden,
            WorkingDirectory = Path.GetDirectoryName(exePath)
        }) ?? throw new InvalidOperationException($"Impossible de démarrer {projectName}.");
    }

    private static string FindBuiltExe(string projectDirectory, string projectName)
    {
        var debugDirectory = Path.Combine(projectDirectory, "bin", "Debug");
        var exePath = Directory.Exists(debugDirectory)
            ? Directory.EnumerateDirectories(debugDirectory)
                .Select(frameworkDirectory => Path.Combine(frameworkDirectory, $"{projectName}.exe"))
                .FirstOrDefault(File.Exists)
            : null;

        return exePath ?? throw new InvalidOperationException($"Impossible de trouver l'exécutable compilé pour {projectName}.");
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Poker.sln")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            throw new InvalidOperationException("Impossible de localiser Poker.sln pour retrouver les autres projets.");
        }

        return directory.FullName;
    }

    protected override void OnClosed(EventArgs e)
    {
        _stream?.Dispose();
        _client?.Dispose();
        foreach (var process in _sessionProcesses)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // Process already gone; nothing to clean up.
            }
        }

        base.OnClosed(e);
    }
}

public sealed class TableRow
{
    public string TableId { get; }
    public int MaxSeats { get; }
    public int HumanCount { get; }
    public string SeatsDisplay { get; }
    public string BlindsDisplay { get; }
    public string StatusDisplay { get; }

    public TableRow(TableSummary summary)
    {
        TableId = summary.TableId;
        MaxSeats = summary.MaxSeats;
        HumanCount = summary.HumanCount;
        SeatsDisplay = $"{summary.HumanCount} humain(s) / {summary.MaxSeats}";
        BlindsDisplay = $"{summary.SmallBlind}/{summary.BigBlind}";
        StatusDisplay = summary.IsStarted ? "En cours" : "En attente du 1er joueur";
    }
}
