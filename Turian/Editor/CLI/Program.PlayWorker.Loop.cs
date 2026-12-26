using System.Threading;
using System.Threading.Channels;
using Silk.NET.Input;

using Turian.Editor.Core.Play;

namespace Turian.Editor.CLI;

public static partial class Program
{
    // The worker's frame loop: applies Studio's controls, ticks the game and streams what it draws.
    sealed class WorkerLoop
    {
        readonly HeadlessProject project;
        readonly PlayModeService play;
        readonly WorkerOutput output;
        readonly SafeAreaService? safeArea;
        readonly PoseStream poses = new();
        readonly Channel<WorkerFrame> frames = Channel.CreateBounded<WorkerFrame>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true,
        });

        ISceneCapture capture;
        uint width;
        uint height;
        uint presentWidth;
        uint presentHeight;
        string clipboardSnapshot = string.Empty;
        long frameSequence;
        long appliedInputSequence;
        bool renderOnce;
        bool sceneWarned;
        bool stepped;
        bool stop;

        public WorkerLoop(HeadlessProject project, PlayModeService play, WorkerOutput output, uint width, uint height)
        {
            this.project = project;
            this.play = play;
            this.output = output;
            this.width = width;
            this.height = height;
            capture = CreateWorkerCapture(project, play, width, height);
            safeArea = play.Services?.GetService<SafeAreaService>();
            safeArea?.SetScreen(new Int2((int)width, (int)height));
        }

        public void Run(WorkerConnection connection, CancellationToken cancellationToken)
        {
            var writing = WriteWorkerFrames(output.Pipe, frames.Reader, output.Session, output.Generation,
                output.Revision, output.Lock, output.Sequence, cancellationToken);
            play.Input.ReadClipboard = () => clipboardSnapshot;
            play.Input.WriteClipboard = text => WriteWorkerClipboard(output.Pipe, text, output.Session,
                output.Generation, output.Revision, output.Sequence, output.Lock, cancellationToken);
            var controls = connection.Controls;
            try
            {
                while (!stop && play.IsActive && !cancellationToken.IsCancellationRequested)
                {
                    var frameStart = Stopwatch.GetTimestamp();
                    if (writing.IsFaulted)
                    {
                        throw new IOException("Play worker frame pipe failed.", writing.Exception);
                    }

                    Frame(controls.Reader);
                    var remaining = FrameBudget - Stopwatch.GetElapsedTime(frameStart);
                    if (remaining > TimeSpan.Zero)
                    {
                        Thread.Sleep(remaining);
                    }
                }
            }
            finally
            {
                play.Input.Clear();
                play.Stop();
                connection.Stop.Cancel();
                controls.Writer.TryComplete();
                frames.Writer.TryComplete();
                capture.Dispose();
            }

            if (controls.Reader.Completion.Exception is { } controlError)
            {
                throw new IOException("Play worker control pipe failed.", controlError);
            }

            connection.Reading.GetAwaiter().GetResult();
            writing.GetAwaiter().GetResult();
        }

        void Frame(ChannelReader<WorkerControl> controls)
        {
            // The ticker clears input edges itself while playing, so only a paused session needs a manual clear.
            if (play.State != PlayState.Playing)
            {
                clipboardSnapshot = string.Empty;
                play.Input.NewFrame();
            }

            stepped = false;
            while (controls.TryRead(out var control))
            {
                Apply(control);
            }

            if (AdvanceWorkerFrame(play, stepped || renderOnce, Render))
            {
                renderOnce = false;
            }

            clipboardSnapshot = string.Empty;
            stop |= controls.Completion.IsCompleted;
        }

        void Render(Node root, double delta)
        {
            capture.Render(root, delta, play.ActiveCamera);
            var image = capture.ReadPixels();
            frames.Writer.TryWrite(new WorkerFrame(++frameSequence, Stopwatch.GetTimestamp(), image,
                appliedInputSequence));
        }

        void Apply(WorkerControl control)
        {
            switch (control.Kind)
            {
                case "resize": Resize(control); break;
                case "present": Present(control); break;
                case "safe-area": SafeArea(control); break;
                case "input": Input(control); break;
                case "text": Text(control); break;
                case "sync": Sync(control); break;
                case "pose": Pose(); break;
                default: ApplyPlayState(control.Kind); break;
            }
        }

        void ApplyPlayState(string kind)
        {
            switch (kind)
            {
                case "pause": ReleaseInput(); play.Pause(); break;
                case "resume": play.Resume(); break;
                case "step": Step(); break;
                case "stop": ReleaseInput(); stop = true; break;
                case "release-all": ReleaseInput(); stop = false; break;
            }
        }

        void ReleaseInput()
        {
            clipboardSnapshot = string.Empty;
            play.Input.Clear();
        }

        void Step()
        {
            if (play.State == PlayState.Paused)
            {
                play.StepFrame();
                stepped = true;
            }
        }

        void Resize(WorkerControl control)
        {
            if (!PlayWorkerProtocol.TryReadDimensions(control.X, control.Y, out var resizedWidth,
                    out var resizedHeight) || (resizedWidth == width && resizedHeight == height))
            {
                return;
            }

            capture.Dispose();
            width = resizedWidth;
            height = resizedHeight;
            capture = CreateWorkerCapture(project, play, width, height);
            capture.SetOutputSize(presentWidth, presentHeight);
            renderOnce = true;
            safeArea?.SetScreen(new Int2((int)width, (int)height));
        }

        void Present(WorkerControl control)
        {
            if (PlayWorkerProtocol.TryReadDimensions(control.X, control.Y, out var newWidth, out var newHeight))
            {
                (presentWidth, presentHeight) = (newWidth, newHeight);
                capture.SetOutputSize(presentWidth, presentHeight);
                renderOnce = true;
            }
        }

        void SafeArea(WorkerControl control)
        {
            if (PlayWorkerProtocol.TryReadSafeArea(control.JsonValue, out var insets))
            {
                safeArea?.SetInsets(insets);
            }
        }

        void Input(WorkerControl control)
        {
            if (control.Key == nameof(Key.V) && control.Down == true)
            {
                clipboardSnapshot = control.JsonValue ?? string.Empty;
            }

            ApplyWorkerInput(play.Input, control);
            appliedInputSequence = control.Sequence;
        }

        void Text(WorkerControl control)
        {
            if (!string.IsNullOrEmpty(control.JsonValue))
            {
                play.Input.TypeText(control.JsonValue);
                appliedInputSequence = control.Sequence;
            }
        }

        void Sync(WorkerControl control)
        {
            if (control.Patch is { } patch)
            {
                ApplyRuntimePatch(play, patch);
                renderOnce = true;
            }

            WriteWorkerRuntime(output.Pipe, CaptureRuntime(play, control.Selected, ref sceneWarned), output.Session,
                output.Generation, output.Revision, output.Sequence, output.Lock, output.Cancellation);
        }

        void Pose() => WriteWorkerPoses(output.Pipe, poses.Capture(play.PlayRoot!), output.Session, output.Generation,
            output.Revision, output.Sequence, output.Lock, output.Cancellation);
    }
}
