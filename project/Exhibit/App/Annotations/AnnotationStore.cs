using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Exhibit.Core;

namespace Exhibit.App.Annotations;

internal sealed class AnnotationStore
{
	private sealed class Entry
	{
		public AnnotationDocument Document { get; }

		public string Path { get; }

		public string Stamp { get; }

		public CanvasPage Page { get; }

		public long SavedRevision { get; set; }

		public long DirtyAt { get; set; }

		public Entry(AnnotationDocument document, string path, string stamp, CanvasPage page)
		{
			Document = document;
			Path = path;
			Stamp = stamp;
			Page = page;
		}
	}

	private sealed record SavedInk(int Format, int Algorithm, string Stamp, double Width, double Height, double PixelWidth, double PixelHeight, StoredStroke[] Strokes);

	private sealed record StoredStroke(BrushKind Kind, string Color, double Width, PointerSource Source, double[][] Points, int Algorithm = 1, int StablePrefixCount = 0, double[][]? RawPoints = null);

	private readonly Dictionary<string, Task<Entry>> _entries = new Dictionary<string, Task<Entry>>(StringComparer.OrdinalIgnoreCase);

	private readonly DispatcherTimer _timer = new DispatcherTimer((DispatcherPriority)4)
	{
		Interval = TimeSpan.FromMilliseconds(400L)
	};

	private Task _saving = Task.CompletedTask;

	private bool _closing;

	public event Action<string>? Notice;

	public AnnotationStore()
	{
		_timer.Tick += (object? _, EventArgs _) =>
		{
			if (_saving.IsCompleted && !_closing)
			{
				Entry entry = ReadyEntries().FirstOrDefault((Entry e) => e.Document.Revision != e.SavedRevision && !e.Document.IsErasing && Environment.TickCount64 - e.DirtyAt > 700);
				if (entry != null)
				{
					_saving = SaveAsync(entry);
				}
			}
		};
		_timer.Start();
	}

	public async Task<AnnotationDocument> OpenAsync(string root, string? source, CanvasPage page)
	{
		root = Path.GetFullPath(root);
		string text = ((source == null) ? "demo-v1" : Path.GetRelativePath(root, Path.GetFullPath(source)));
		string text2 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToUpperInvariant())));
		string path = Path.Combine(root, ".annotations", text2 + ".json");
		string text3 = ((source != null) ? (await Task.Run(() =>
		{
			FileInfo fileInfo = new FileInfo(source);
			return fileInfo.Length + ":" + fileInfo.LastWriteTimeUtc.Ticks;
		})) : "demo-v1");
		string text4 = text3;
		string key = path + ":" + text4;
		if (!_entries.TryGetValue(key, out Task<Entry> value))
		{
			value = (_entries[key] = LoadAsync(path, text4, page));
		}
		return (await value).Document;
	}

	private async Task<Entry> LoadAsync(string path, string stamp, CanvasPage page)
	{
		(SavedInk Data, string Message) loaded = await Task.Run(() => Read(path, stamp, page));
		AnnotationDocument document = new AnnotationDocument();
		document.Notice += (string message) =>
		{
			Notice?.Invoke(message);
		};
		Entry entry = new Entry(document, path, stamp, page);
		var (savedInk, _) = loaded;
		if ((object)savedInk != null)
		{
			int batch = 0;
			StoredStroke[] strokes = savedInk.Strokes;
			foreach (StoredStroke stored in strokes)
			{
				document.Load(new _003C_003Ez__ReadOnlySingleElementList<CachedInkStroke>(InkBuilder.Restore(ToRecord(stored))));
				int num2 = batch + 1;
				batch = num2;
				if (num2 % 32 == 0)
				{
					await Dispatcher.Yield((DispatcherPriority)4);
				}
			}
		}
		string item = loaded.Message;
		if (item != null)
		{
			Notice?.Invoke(item);
		}
		document.Changed += () =>
		{
			entry.DirtyAt = Environment.TickCount64;
			Entry[] source = ReadyEntries().ToArray();
			long num3 = source.Sum((Entry e) => e.Document.HistoryBytes);
			foreach (Entry item2 in source.OrderBy((Entry e) => e.DirtyAt))
			{
				while (num3 > 67108864)
				{
					long historyBytes = item2.Document.HistoryBytes;
					if (!item2.Document.TrimOldestHistory())
					{
						break;
					}
					num3 -= historyBytes - item2.Document.HistoryBytes;
				}
			}
		};
		return entry;
	}

	private static (SavedInk? Data, string? Message) Read(string path, string stamp, CanvasPage page)
	{
		Exception ex = null;
		string[] array = new string[2]
		{
			path,
			path + ".bak"
		};
		foreach (string text in array)
		{
			if (!File.Exists(text))
			{
				continue;
			}
			try
			{
				if (new FileInfo(text).Length > 67108864)
				{
					throw new InvalidDataException("批注文件超过64MB读取预算");
				}
				SavedInk? savedInk = JsonSerializer.Deserialize<SavedInk>(File.ReadAllText(text)) ?? throw new InvalidDataException("批注文件为空");
				Validate(savedInk, stamp, page);
				return (Data: savedInk, Message: (text == path) ? null : "批注文件异常，已从上一份备份恢复");
			}
			catch (Exception ex2) when ((ex2 is IOException || ex2 is UnauthorizedAccessException || ex2 is JsonException || ex2 is ArgumentException || ex2 is FormatException || ex2 is OverflowException || ex2 is NotSupportedException) ? true : false)
			{
				ex = ex2;
			}
		}
		return (Data: null, Message: (ex == null) ? null : ("批注暂未恢复，旧文件已保留：" + ex.Message));
	}

	private async Task SaveAsync(Entry entry)
	{
		if (entry.Document.IsErasing)
		{
			return;
		}
		long revision = entry.Document.Revision;
		RecordedInk[] records = (from CachedInkStroke s in (IEnumerable)entry.Document.Strokes
			select s.Record).ToArray();
		try
		{
			await Task.Run(() =>
			{
				SavedInk value = new SavedInk(3, 3, entry.Stamp, entry.Page.Width, entry.Page.Height, entry.Page.PixelWidth, entry.Page.PixelHeight, records.Select(ToStored).ToArray());
				Directory.CreateDirectory(Path.GetDirectoryName(entry.Path));
				string text = entry.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try
				{
					using (FileStream fileStream = new FileStream(text, FileMode.CreateNew, FileAccess.Write, FileShare.None))
					{
						JsonSerializer.Serialize(fileStream, value);
						fileStream.Flush(flushToDisk: true);
					}
					if (File.Exists(entry.Path))
					{
						File.Replace(text, entry.Path, entry.Path + ".bak", ignoreMetadataErrors: true);
					}
					else
					{
						File.Move(text, entry.Path);
					}
				}
				finally
				{
					if (File.Exists(text))
					{
						File.Delete(text);
					}
				}
			});
			entry.SavedRevision = revision;
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			entry.DirtyAt = Environment.TickCount64 + 5000;
			Notice?.Invoke("批注仍在内存中，保存失败：" + ex.Message);
		}
	}

	public async Task FlushAsync()
	{
		_closing = true;
		_timer.Stop();
		await _saving;
		Task<Entry>[] array = _entries.Values.ToArray();
		foreach (Task<Entry> task in array)
		{
			Entry entry;
			try
			{
				entry = await task;
			}
			catch (IOException)
			{
				continue;
			}
			if (entry.Document.Revision != entry.SavedRevision)
			{
				await SaveAsync(entry);
			}
		}
	}

	private IEnumerable<Entry> ReadyEntries()
	{
		return from t in _entries.Values
			where t.IsCompletedSuccessfully
			select t.Result;
	}

	private static void Validate(SavedInk data, string stamp, CanvasPage page)
	{
		int format = data.Format;
		bool flag = (uint)(format - 1) <= 2u;
		bool flag2 = !flag;
		if (!flag2)
		{
			int algorithm = data.Algorithm;
			bool flag3 = (uint)(algorithm - 1) <= 2u;
			flag2 = !flag3;
		}
		if (flag2 || data.Stamp != stamp || data.Width != page.Width || data.Height != page.Height || data.PixelWidth != page.PixelWidth || data.PixelHeight != page.PixelHeight || data.Strokes == null || data.Strokes.Length > 20000)
		{
			throw new InvalidDataException("批注版本或照片身份不匹配");
		}
		long num = 0L;
		long num2 = 0L;
		StoredStroke[] strokes = data.Strokes;
		format = 0;
		while (format < strokes.Length)
		{
			StoredStroke storedStroke = strokes[format];
			flag2 = (object)storedStroke == null || !Enum.IsDefined(storedStroke.Kind) || !Enum.IsDefined(storedStroke.Source) || !double.IsFinite(storedStroke.Width);
			if (!flag2)
			{
				double width = storedStroke.Width;
				bool flag3 = ((width < 0.01 || width > 4096.0) ? true : false);
				flag2 = flag3;
			}
			flag = flag2;
			if (!flag)
			{
				int algorithm = storedStroke.Algorithm;
				bool flag3 = (uint)(algorithm - 1) <= 2u;
				flag = !flag3;
			}
			if (!flag)
			{
				double[][] points = storedStroke.Points;
				if (points != null && points.Length > 0 && (num += storedStroke.Points.Length) <= 250000)
				{
					if (storedStroke.StablePrefixCount < 0 || storedStroke.StablePrefixCount >= storedStroke.Points.Length || storedStroke.StablePrefixCount % 32 != 0)
					{
						throw new InvalidDataException("批注缓存边界无效");
					}
					_ = (Color)ColorConverter.ConvertFromString(storedStroke.Color);
					double num3 = double.NegativeInfinity;
					points = storedStroke.Points;
					foreach (double[] array in points)
					{
						if (array != null)
						{
							int num4 = array.Length;
							if (num4 == 8 || num4 == 10)
							{
								flag = true;
								goto IL_0208;
							}
						}
						flag = false;
						goto IL_0208;
						IL_0208:
						flag2 = !flag || array.Any((double v) => !double.IsFinite(v)) || array[0] < 0.0 || array[0] > page.Width || array[1] < 0.0 || array[1] > page.Height || array[4] < num3;
						if (!flag2)
						{
							bool flag4 = array[5] != -1.0;
							if (flag4)
							{
								double width = array[5];
								bool flag5 = ((width < 0.0 || width > 1.0) ? true : false);
								flag4 = flag5;
							}
							flag2 = flag4;
						}
						bool flag3 = flag2;
						if (!flag3)
						{
							double width = array[6];
							bool flag4 = ((width <= 0.0 || width > 4096.0) ? true : false);
							flag3 = flag4;
						}
						bool flag6 = flag3;
						if (!flag6)
						{
							double width = array[7];
							bool flag4 = ((width < 0.0 || width > 1.0) ? true : false);
							flag6 = flag4;
						}
						if (flag6)
						{
							throw new InvalidDataException("批注点数据无效");
						}
						if (array.Length == 10 && (array[8] < -4096.0 || array[8] > page.Width + 4096.0 || array[9] < -4096.0 || array[9] > page.Height + 4096.0))
						{
							throw new InvalidDataException("批注平滑点超出范围");
						}
						num3 = array[4];
					}
					double[][] rawPoints = storedStroke.RawPoints;
					if (rawPoints != null)
					{
						if ((num2 += rawPoints.Length) > 500000)
						{
							throw new InvalidDataException("批注原始输入超过预算");
						}
						num3 = double.NegativeInfinity;
						points = rawPoints;
						foreach (double[] array2 in points)
						{
							bool flag6 = array2 == null || array2.Length != 6 || array2.Any((double v) => !double.IsFinite(v)) || array2[0] < 0.0 || array2[0] > page.Width || array2[1] < 0.0 || array2[1] > page.Height || array2[4] < num3;
							if (!flag6)
							{
								bool flag3 = array2[5] != -1.0;
								if (flag3)
								{
									double width = array2[5];
									flag2 = ((width < 0.0 || width > 1.0) ? true : false);
									flag3 = flag2;
								}
								flag6 = flag3;
							}
							if (flag6)
							{
								throw new InvalidDataException("批注原始输入无效");
							}
							num3 = array2[4];
						}
					}
					format++;
					continue;
				}
			}
			throw new InvalidDataException("批注数据超过预算或笔刷无效");
		}
	}

	private static StoredStroke ToStored(RecordedInk record)
	{
		return new StoredStroke(record.Settings.Kind, ((object)record.Settings.Color/*cast due to constrained. prefix*/).ToString(), record.Settings.Width, record.Source, record.Samples.Select((InkSample s, int i) =>
		{
			double[] array = new double[10];
			Point val = s.Position;
			array[0] = val.X;
			val = s.Position;
			array[1] = val.Y;
			val = s.ScreenPosition;
			array[2] = val.X;
			val = s.ScreenPosition;
			array[3] = val.Y;
			array[4] = s.TimeMs;
			float? devicePressure = s.DevicePressure;
			float num;
			if (devicePressure.HasValue)
			{
				float valueOrDefault = devicePressure.GetValueOrDefault();
				num = valueOrDefault;
			}
			else
			{
				num = -1f;
			}
			array[5] = num;
			array[6] = record.Nodes[i].Radius;
			array[7] = record.Nodes[i].Pressure;
			val = record.Nodes[i].Position;
			array[8] = val.X;
			val = record.Nodes[i].Position;
			array[9] = val.Y;
			return array;
		}).ToArray(), record.Algorithm, record.StablePrefixCount, record.RawSamples?.Select((InkSample s) =>
		{
			double[] array = new double[6];
			Point val = s.Position;
			array[0] = val.X;
			val = s.Position;
			array[1] = val.Y;
			val = s.ScreenPosition;
			array[2] = val.X;
			val = s.ScreenPosition;
			array[3] = val.Y;
			array[4] = s.TimeMs;
			float? devicePressure = s.DevicePressure;
			float num;
			if (devicePressure.HasValue)
			{
				float valueOrDefault = devicePressure.GetValueOrDefault();
				num = valueOrDefault;
			}
			else
			{
				num = -1f;
			}
			array[5] = num;
			return array;
		}).ToArray());
	}

	private static RecordedInk ToRecord(StoredStroke stored)
	{
		return new RecordedInk(new BrushSettings(stored.Kind, (Color)ColorConverter.ConvertFromString(stored.Color), stored.Width), stored.Source, stored.Points.Select((double[] p) =>
		{
			return new InkSample(new Point(p[0], p[1]), new Point(p[2], p[3]), p[4], (p[5] < 0.0) ? ((float?)null) : new float?((float)p[5]));
		}).ToArray(), stored.Points.Select((double[] p) =>
		{
			return new InkNode((p.Length == 10) ? new Point(p[8], p[9]) : new Point(p[0], p[1]), p[6], (float)p[7]);
		}).ToArray(), stored.Algorithm, stored.StablePrefixCount, stored.RawPoints?.Select((double[] p) =>
		{
			return new InkSample(new Point(p[0], p[1]), new Point(p[2], p[3]), p[4], (p[5] < 0.0) ? ((float?)null) : new float?((float)p[5]));
		}).ToArray());
	}
}
