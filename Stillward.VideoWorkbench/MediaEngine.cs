using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Stillward.VideoWorkbench;

public sealed class MediaEngine
{
	private Process? process;

	private CancellationTokenSource? cancellation;

	public bool IsRunning => cancellation != null;

	public event Action<JobProgress>? Progress;

	public event Action<JobResult>? Completed;

	private async Task RunAiDenoiseAsync(JobRequest request, List<string> temps, CancellationToken token)
	{
		string output = Path.GetFullPath(request.Output);
		if (request.Inputs.Any((string input) => Path.GetFullPath(input).Equals(output, StringComparison.OrdinalIgnoreCase)))
		{
			throw new ArgumentException("输出位置不能与输入文件相同。");
		}
		string extension = Path.GetExtension(output).ToLowerInvariant();
		bool flag;
		switch (extension)
		{
		case ".mp4":
		case ".m4a":
		case ".wav":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw new ArgumentException("AI 降噪输出支持 MP4、M4A 或 WAV。");
		}
		string preset = S(request.Options, "preset", "balanced");
		switch (preset)
		{
		case "gentle":
		case "balanced":
		case "strong":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw new ArgumentException("未知的 AI 降噪模式。");
		}
		string runtime = Path.Combine(AppContext.BaseDirectory, "tools", "rnnoise");
		string node = Path.Combine(runtime, "node.exe");
		string script = Path.Combine(runtime, "denoise.mjs");
		if (!new string[4]
		{
			node,
			script,
			Path.Combine(runtime, "rnnoise.js"),
			Path.Combine(runtime, "package.json")
		}.All(File.Exists))
		{
			throw new FileNotFoundException("本地 RNNoise 组件缺失，请使用完整程序目录。不会降级为普通滤波。");
		}
		string id = Guid.NewGuid().ToString("N");
		string pcm = Path.Combine(Path.GetTempPath(), "stillward-" + id + "-source.pcm");
		string cleaned = Path.Combine(Path.GetTempPath(), "stillward-" + id + "-clean.pcm");
		string encoded = Path.Combine(Path.GetDirectoryName(output), ".stillward-" + id + extension);
		temps.AddRange(new _003C_003Ez__ReadOnlyArray<string>(new string[3] { pcm, cleaned, encoded }));
		string ffmpeg = FindFfmpeg();
		this.Progress?.Invoke(new JobProgress(8, "拆分音轨", "正在读取 48 kHz 音频", "prepare"));
		await RunDenoiseProcess(ffmpeg, new _003C_003Ez__ReadOnlyArray<string>(new string[19]
		{
			"-hide_banner",
			"-nostdin",
			"-loglevel",
			"error",
			"-y",
			"-i",
			request.Inputs[0],
			"-map",
			"0:a:0",
			"-vn",
			"-ar",
			"48000",
			"-ac",
			"2",
			"-c:a",
			"pcm_s16le",
			"-f",
			"s16le",
			pcm
		}), token);
		if (new FileInfo(pcm).Length == 0L)
		{
			throw new InvalidOperationException("素材中没有可处理的音频。");
		}
		this.Progress?.Invoke(new JobProgress(25, "AI 正在降噪", "RNNoise · 本地神经网络推理", "process"));
		await RunDenoiseProcess(node, new _003C_003Ez__ReadOnlyArray<string>(new string[5] { script, pcm, cleaned, preset, "2" }), token, delegate(string line)
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(line);
			int num = Math.Clamp(jsonDocument.RootElement.GetProperty("percent").GetInt32(), 0, 100);
			this.Progress?.Invoke(new JobProgress(25 + num * 60 / 100, "AI 正在降噪", $"RNNoise · {num}%", "process"));
		});
		if (!File.Exists(cleaned) || new FileInfo(cleaned).Length != new FileInfo(pcm).Length)
		{
			throw new InvalidOperationException("AI 输出长度异常，未写入目标文件。");
		}
		this.Progress?.Invoke(new JobProgress(88, "正在导出", (extension == ".mp4") ? "将净化音轨合回视频，画面不重新编码" : "正在写入净化音频", "process"));
		List<string> args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" };
		if (extension == ".mp4")
		{
			args.AddRange(new _003C_003Ez__ReadOnlyArray<string>(new string[2]
			{
				"-i",
				request.Inputs[0]
			}));
		}
		args.AddRange(new _003C_003Ez__ReadOnlyArray<string>(new string[8] { "-f", "s16le", "-ar", "48000", "-ac", "2", "-i", cleaned }));
		if (extension == ".mp4")
		{
			args.AddRange(new _003C_003Ez__ReadOnlyArray<string>(new string[8] { "-map", "0:v:0?", "-map", "1:a:0", "-map_metadata", "0", "-c:v", "copy" }));
		}
		else
		{
			args.AddRange(new _003C_003Ez__ReadOnlyArray<string>(new string[3] { "-map", "0:a:0", "-vn" }));
		}
		args.AddRange((!(extension == ".wav")) ? new string[6] { "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart" } : new string[2] { "-c:a", "pcm_s16le" });
		args.Add(encoded);
		await RunDenoiseProcess(ffmpeg, args, token);
		token.ThrowIfCancellationRequested();
		if (!File.Exists(encoded) || new FileInfo(encoded).Length == 0L)
		{
			throw new InvalidOperationException("未生成有效的输出文件。");
		}
		File.Move(encoded, output, overwrite: true);
	}

	private async Task RunDenoiseProcess(string executable, IEnumerable<string> arguments, CancellationToken token, Action<string>? stdout = null)
	{
		token.ThrowIfCancellationRequested();
		ProcessStartInfo info = new ProcessStartInfo(executable)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8
		};
		info.Environment.Remove("NODE_OPTIONS");
		info.Environment.Remove("NODE_PATH");
		foreach (string argument in arguments)
		{
			info.ArgumentList.Add(argument);
		}
		Process child = new Process
		{
			StartInfo = info
		};
		try
		{
			Queue<string> log = new Queue<string>();
			process = child;
			try
			{
				child.Start();
				using (token.Register(delegate
				{
					try
					{
						if (!child.HasExited)
						{
							child.Kill(entireProcessTree: true);
						}
					}
					catch (InvalidOperationException)
					{
					}
				}))
				{
					await Task.WhenAll(ReadOutput(), ReadLog(child.StandardError, log, token), child.WaitForExitAsync(token));
					token.ThrowIfCancellationRequested();
					if (child.ExitCode != 0)
					{
						throw new InvalidOperationException("本地处理失败：\n" + string.Join(Environment.NewLine, log.TakeLast(12)));
					}
				}
			}
			finally
			{
				try
				{
					if (!child.HasExited)
					{
						child.Kill(entireProcessTree: true);
						await child.WaitForExitAsync();
					}
				}
				catch (InvalidOperationException)
				{
				}
				process = null;
			}
		}
		finally
		{
			if (child != null)
			{
				((IDisposable)child).Dispose();
			}
		}
		async Task ReadOutput()
		{
			while (true)
			{
				string line = await child.StandardOutput.ReadLineAsync(token);
				if (line == null)
				{
					break;
				}
				if (!string.IsNullOrWhiteSpace(line))
				{
					stdout?.Invoke(line);
				}
			}
		}
	}

	public string DescribeFfmpeg()
	{
		try
		{
			return Path.GetFileName(FindFfmpeg()) + " · 本地进程";
		}
		catch
		{
			return "未找到 FFmpeg";
		}
	}

	public void Cancel()
	{
		cancellation?.Cancel();
		try
		{
			Process process = this.process;
			if (process != null && !process.HasExited)
			{
				this.process.Kill(entireProcessTree: true);
			}
		}
		catch
		{
		}
	}

	public async Task RunAsync(JobRequest request)
	{
		if (IsRunning)
		{
			throw new InvalidOperationException("已有本地任务正在运行。");
		}
		List<string> temps = new List<string>();
		cancellation = new CancellationTokenSource();
		try
		{
			Validate(request);
			this.Progress?.Invoke(new JobProgress(3, "准备本地引擎", "正在验证输入与输出路径", "prepare"));
			if (request.Operation == "denoise")
			{
				await RunAiDenoiseAsync(request, temps, cancellation.Token);
				this.Progress?.Invoke(new JobProgress(100, "AI 降噪完成", "输出文件已写入磁盘", "done"));
				this.Completed?.Invoke(new JobResult(Success: true, "AI 降噪完成", "RNNoise 已在本机完成处理。", request.Output));
				return;
			}
			ProcessStartInfo psi = new ProcessStartInfo(FindFfmpeg())
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8
			};
			foreach (string value in new string[2] { "-hide_banner", "-y" }.Concat(Build(request, temps)).Concat(new _003C_003Ez__ReadOnlyArray<string>(new string[3] { "-progress", "pipe:1", "-nostats" })))
			{
				psi.ArgumentList.Add(value);
			}
			process = new Process
			{
				StartInfo = psi
			};
			Queue<string> log = new Queue<string>();
			process.Start();
			this.Progress?.Invoke(new JobProgress(12, Title(request.Operation), "FFmpeg 正在读取素材", "process"));
			await Task.WhenAll(ReadProgress(process.StandardOutput, request.Operation, cancellation.Token), ReadLog(process.StandardError, log, cancellation.Token), process.WaitForExitAsync(cancellation.Token));
			if (process.ExitCode != 0)
			{
				throw new InvalidOperationException(string.Join(Environment.NewLine, log.TakeLast(12)));
			}
			this.Progress?.Invoke(new JobProgress(100, "处理完成", "输出文件已安全写入磁盘", "done"));
			this.Completed?.Invoke(new JobResult(Success: true, "处理完成", "文件只在本机处理，没有上传。", request.Output));
		}
		catch (OperationCanceledException)
		{
			this.Completed?.Invoke(new JobResult(Success: false, "任务已取消", (request.Operation == "denoise") ? "AI 处理已停止，未替换目标文件。" : "未完成的输出文件可能无法播放，可以安全删除。", request.Output));
		}
		catch (Exception ex2)
		{
			this.Completed?.Invoke(new JobResult(Success: false, "处理失败", ex2.Message, request.Output));
		}
		finally
		{
			process?.Dispose();
			process = null;
			cancellation?.Dispose();
			cancellation = null;
			foreach (string file in temps)
			{
				try
				{
					File.Delete(file);
				}
				catch
				{
				}
			}
		}
	}

	private async Task ReadProgress(StreamReader reader, string operation, CancellationToken token)
	{
		int pulse = 15;
		while (true)
		{
			string line = await reader.ReadLineAsync(token);
			if (line != null)
			{
				if (line.StartsWith("progress="))
				{
					pulse = (line.EndsWith("end") ? 98 : Math.Min(92, pulse + 4));
					this.Progress?.Invoke(new JobProgress(pulse, Title(operation), "本地媒体管线正在工作", "process"));
				}
				continue;
			}
			break;
		}
	}

	private static async Task ReadLog(StreamReader reader, Queue<string> log, CancellationToken token)
	{
		while (true)
		{
			string line = await reader.ReadLineAsync(token);
			if (line == null)
			{
				break;
			}
			if (!string.IsNullOrWhiteSpace(line))
			{
				log.Enqueue(line.Trim());
				while (log.Count > 40)
				{
					log.Dequeue();
				}
			}
		}
	}

	private static string Title(string op)
	{
		return op switch
		{
			"extract" => "正在分离音轨",
			"replace" => "正在重新封装",
			"denoise" => "正在抑制背景噪声",
			"trim" => "正在导出片段",
			"merge" => "正在顺序合并",
			"text" => "正在渲染文字",
			"erase" => "正在处理固定区域",
			_ => "正在处理",
		};
	}

	private static string FindFfmpeg()
	{
		return new string[2]
		{
			Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe"),
			Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")
		}.Concat(from p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
			select Path.Combine(p, "ffmpeg.exe")).FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("未找到 FFmpeg。请重新运行 build-native.ps1，或把 ffmpeg.exe 放进程序旁的 tools 文件夹。");
	}

	private static void Validate(JobRequest r)
	{
		if (r.Inputs.Count == 0 || r.Inputs.Any((string p) => !File.Exists(p)))
		{
			throw new ArgumentException("请选择有效的输入文件。");
		}
		if (string.IsNullOrWhiteSpace(r.Output))
		{
			throw new ArgumentException("请选择输出文件。");
		}
		string dir = Path.GetDirectoryName(r.Output);
		if (!string.IsNullOrWhiteSpace(dir))
		{
			Directory.CreateDirectory(dir);
		}
		if (r.Operation == "merge" && r.Inputs.Count < 2)
		{
			throw new ArgumentException("合并至少需要两个视频。");
		}
		if (r.Operation == "replace" && (string.IsNullOrWhiteSpace(r.Secondary) || !File.Exists(r.Secondary)))
		{
			throw new ArgumentException("请选择要合并的新音轨。");
		}
	}

	private static List<string> Build(JobRequest r, List<string> temps)
	{
		return r.Operation switch
		{
			"extract" => Extract(r),
			"replace" => Replace(r),
			"trim" => Trim(r),
			"merge" => Merge(r),
			"text" => Text(r, temps),
			"erase" => Erase(r),
			_ => throw new ArgumentException("未知的处理能力。"),
		};
	}

	private static List<string> Extract(JobRequest r)
	{
		string[] codec = S(r.Options, "format", "m4a") switch
		{
			"wav" => new string[2] { "-c:a", "pcm_s16le" },
			"flac" => new string[2] { "-c:a", "flac" },
			"mp3" => new string[4] { "-c:a", "libmp3lame", "-q:a", "2" },
			_ => new string[4] { "-c:a", "aac", "-b:a", "192k" },
		};
		List<string> list = new List<string>();
		list.Add("-i");
		list.Add(r.Inputs[0]);
		list.Add("-map");
		list.Add("0:a:0");
		list.Add("-vn");
		list.AddRange(codec);
		list.Add(r.Output);
		return list;
	}

	private static List<string> Replace(JobRequest r)
	{
		int num = 18;
		List<string> list = new List<string>(num);
		CollectionsMarshal.SetCount(list, num);
		Span<string> span = CollectionsMarshal.AsSpan(list);
		int num2 = 0;
		span[num2] = "-i";
		num2++;
		span[num2] = r.Inputs[0];
		num2++;
		span[num2] = "-i";
		num2++;
		span[num2] = r.Secondary;
		num2++;
		span[num2] = "-map";
		num2++;
		span[num2] = "0:v:0";
		num2++;
		span[num2] = "-map";
		num2++;
		span[num2] = "1:a:0";
		num2++;
		span[num2] = "-c:v";
		num2++;
		span[num2] = "copy";
		num2++;
		span[num2] = "-c:a";
		num2++;
		span[num2] = "aac";
		num2++;
		span[num2] = "-b:a";
		num2++;
		span[num2] = "192k";
		num2++;
		span[num2] = "-shortest";
		num2++;
		span[num2] = "-movflags";
		num2++;
		span[num2] = "+faststart";
		num2++;
		span[num2] = r.Output;
		num2++;
		return list;
	}

	private static List<string> Trim(JobRequest r)
	{
		(string, string) tuple = Range(r.Options);
		string start = tuple.Item1;
		string end = tuple.Item2;
		int num = 19;
		List<string> list = new List<string>(num);
		CollectionsMarshal.SetCount(list, num);
		Span<string> span = CollectionsMarshal.AsSpan(list);
		int num2 = 0;
		span[num2] = "-ss";
		num2++;
		span[num2] = start;
		num2++;
		span[num2] = "-to";
		num2++;
		span[num2] = end;
		num2++;
		span[num2] = "-i";
		num2++;
		span[num2] = r.Inputs[0];
		num2++;
		span[num2] = "-c:v";
		num2++;
		span[num2] = "libx264";
		num2++;
		span[num2] = "-preset";
		num2++;
		span[num2] = "veryfast";
		num2++;
		span[num2] = "-crf";
		num2++;
		span[num2] = "20";
		num2++;
		span[num2] = "-c:a";
		num2++;
		span[num2] = "aac";
		num2++;
		span[num2] = "-b:a";
		num2++;
		span[num2] = "192k";
		num2++;
		span[num2] = "-movflags";
		num2++;
		span[num2] = "+faststart";
		num2++;
		span[num2] = r.Output;
		num2++;
		return list;
	}

	private static List<string> Merge(JobRequest r)
	{
		int w = I(r.Options, "width", 1920);
		int h = I(r.Options, "height", 1080);
		List<string> a = new List<string>();
		for (int i = 0; i < r.Inputs.Count; i++)
		{
			a.AddRange(new _003C_003Ez__ReadOnlyArray<string>(new string[2]
			{
				"-i",
				r.Inputs[i]
			}));
		}
		List<string> f = new List<string>();
		StringBuilder links = new StringBuilder();
		for (int j = 0; j < r.Inputs.Count; j++)
		{
			f.Add($"[{j}:v]scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30[v{j}]");
			f.Add($"[{j}:a]aresample=async=1:first_pts=0[a{j}]");
			StringBuilder stringBuilder = links;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(6, 2, stringBuilder);
			handler.AppendLiteral("[v");
			handler.AppendFormatted(j);
			handler.AppendLiteral("][a");
			handler.AppendFormatted(j);
			handler.AppendLiteral("]");
			stringBuilder.Append(ref handler);
		}
		f.Add($"{links}concat=n={r.Inputs.Count}:v=1:a=1[v][a]");
		a.AddRange(new _003C_003Ez__ReadOnlyArray<string>(new string[19]
		{
			"-filter_complex",
			string.Join(';', f),
			"-map",
			"[v]",
			"-map",
			"[a]",
			"-c:v",
			"libx264",
			"-preset",
			"veryfast",
			"-crf",
			"20",
			"-c:a",
			"aac",
			"-b:a",
			"192k",
			"-movflags",
			"+faststart",
			r.Output
		}));
		return a;
	}

	private static List<string> Text(JobRequest r, List<string> temps)
	{
		(string, string) tuple = Range(r.Options);
		string start = tuple.Item1;
		string end = tuple.Item2;
		string textPath = Path.Combine(Path.GetTempPath(), $"stillward-text-{Guid.NewGuid():N}.txt");
		File.WriteAllText(textPath, S(r.Options, "text", "Stillward"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		temps.Add(textPath);
		string font = new string[3] { "msyh.ttc", "simhei.ttf", "arial.ttf" }.Select((string n) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", n)).FirstOrDefault(File.Exists);
		string fontPart = ((font == null) ? "" : ("fontfile='" + FP(font) + "':"));
		string filter = $"drawtext={fontPart}textfile='{FP(textPath)}':x={I(r.Options, "x", 50)}:y={I(r.Options, "y", 50)}:fontsize={I(r.Options, "fontSize", 42)}:fontcolor={DrawTextColor(r.Options)}:borderw=2:bordercolor=black@0.75:enable='between(t,{start},{end})'";
		int num = 15;
		List<string> list = new List<string>(num);
		CollectionsMarshal.SetCount(list, num);
		Span<string> span = CollectionsMarshal.AsSpan(list);
		int num2 = 0;
		span[num2] = "-i";
		num2++;
		span[num2] = r.Inputs[0];
		num2++;
		span[num2] = "-vf";
		num2++;
		span[num2] = filter;
		num2++;
		span[num2] = "-c:v";
		num2++;
		span[num2] = "libx264";
		num2++;
		span[num2] = "-preset";
		num2++;
		span[num2] = "veryfast";
		num2++;
		span[num2] = "-crf";
		num2++;
		span[num2] = "20";
		num2++;
		span[num2] = "-c:a";
		num2++;
		span[num2] = "copy";
		num2++;
		span[num2] = "-movflags";
		num2++;
		span[num2] = "+faststart";
		num2++;
		span[num2] = r.Output;
		num2++;
		return list;
	}

	private static List<string> Erase(JobRequest r)
	{
		(string, string) tuple = Range(r.Options);
		string start = tuple.Item1;
		string end = tuple.Item2;
		int x = I(r.Options, "x", 20);
		int y = I(r.Options, "y", 20);
		int w = I(r.Options, "width", 240);
		int h = I(r.Options, "height", 80);
		if (x < 0 || y < 0 || w < 2 || h < 2)
		{
			throw new ArgumentException("区域坐标或尺寸无效。");
		}
		Span<string> span;
		int num2;
		int num;
		if (S(r.Options, "mode", "blur") == "cover")
		{
			num = 15;
			List<string> list = new List<string>(num);
			CollectionsMarshal.SetCount(list, num);
			span = CollectionsMarshal.AsSpan(list);
			num2 = 0;
			span[num2] = "-i";
			num2++;
			span[num2] = r.Inputs[0];
			num2++;
			span[num2] = "-vf";
			num2++;
			span[num2] = $"drawbox=x={x}:y={y}:w={w}:h={h}:color=black@1:t=fill:enable='between(t,{start},{end})'";
			num2++;
			span[num2] = "-c:v";
			num2++;
			span[num2] = "libx264";
			num2++;
			span[num2] = "-preset";
			num2++;
			span[num2] = "veryfast";
			num2++;
			span[num2] = "-crf";
			num2++;
			span[num2] = "20";
			num2++;
			span[num2] = "-c:a";
			num2++;
			span[num2] = "copy";
			num2++;
			span[num2] = "-movflags";
			num2++;
			span[num2] = "+faststart";
			num2++;
			span[num2] = r.Output;
			num2++;
			return list;
		}
		string graph = $"[0:v]split=2[base][area];[area]crop={w}:{h}:{x}:{y},boxblur=5:2[blur];[base][blur]overlay={x}:{y}:enable='between(t,{start},{end})'[v]";
		num2 = 19;
		List<string> list2 = new List<string>(num2);
		CollectionsMarshal.SetCount(list2, num2);
		span = CollectionsMarshal.AsSpan(list2);
		num = 0;
		span[num] = "-i";
		num++;
		span[num] = r.Inputs[0];
		num++;
		span[num] = "-filter_complex";
		num++;
		span[num] = graph;
		num++;
		span[num] = "-map";
		num++;
		span[num] = "[v]";
		num++;
		span[num] = "-map";
		num++;
		span[num] = "0:a?";
		num++;
		span[num] = "-c:v";
		num++;
		span[num] = "libx264";
		num++;
		span[num] = "-preset";
		num++;
		span[num] = "veryfast";
		num++;
		span[num] = "-crf";
		num++;
		span[num] = "20";
		num++;
		span[num] = "-c:a";
		num++;
		span[num] = "copy";
		num++;
		span[num] = "-movflags";
		num++;
		span[num] = "+faststart";
		num++;
		span[num] = r.Output;
		num++;
		return list2;
	}

	private static (string, string) Range(JsonElement o)
	{
		string start = Seconds(S(o, "start", "0"));
		string end = Seconds(S(o, "end", "5"));
		if (double.Parse(end, CultureInfo.InvariantCulture) <= double.Parse(start, CultureInfo.InvariantCulture))
		{
			throw new ArgumentException("结束时间必须大于开始时间。");
		}
		return (start, end);
	}

	private static string Seconds(string value)
	{
		if (value.Contains(':') && TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var t))
		{
			return t.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
		}
		if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n >= 0.0)
		{
			return n.ToString("0.###", CultureInfo.InvariantCulture);
		}
		throw new ArgumentException("时间应为秒、MM:SS 或 HH:MM:SS。");
	}

	private static int I(JsonElement o, string name, int fallback)
	{
		if (!o.TryGetProperty(name, out var v) || !v.TryGetInt32(out var n))
		{
			return fallback;
		}
		return n;
	}

	private static string S(JsonElement o, string name, string fallback)
	{
		if (!o.TryGetProperty(name, out var v))
		{
			return fallback;
		}
		return v.GetString() ?? fallback;
	}

	private static string DrawTextColor(JsonElement options)
	{
		string value = S(options, "textColor", "#FFFFFF");
		if (value.Length != 7 || value[0] != '#') throw new ArgumentException("文字颜色格式无效。");
		for (int index = 1; index < value.Length; index++)
		{
			char digit = value[index];
			if (!((digit >= '0' && digit <= '9') || (digit >= 'A' && digit <= 'F') || (digit >= 'a' && digit <= 'f')))
				throw new ArgumentException("文字颜色格式无效。");
		}
		return "0x" + value.Substring(1).ToUpperInvariant();
	}

	private static string FP(string path)
	{
		return Path.GetFullPath(path).Replace('\\', '/').Replace(":", "\\:")
			.Replace("'", "\\'");
	}
}
