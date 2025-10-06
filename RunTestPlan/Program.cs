using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RunTestPlan.Models;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SqlTypes;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.Serialization;

namespace TestsigmaBatchOrchestrator
{
	public class Program
	{
		private const string RESET = "\u001b[0m";
		private static ConcurrentBag<string> _SUCCESS_LIST = new ConcurrentBag<string>();
		private static ConcurrentBag<string> _NOT_EXECUTE_LIST = new ConcurrentBag<string>();
		private static ConcurrentBag<string> _FAIL_LIST = new ConcurrentBag<string>();

		private static ConcurrentDictionary<string, string> _FAIL_DIC = new ConcurrentDictionary<string, string>();
		private static readonly HttpClient http = new HttpClient(new HttpClientHandler
		{
			// Nếu môi trường nội bộ có cert tự ký, có thể bật dòng dưới (không khuyến nghị cho prod)
			ServerCertificateCustomValidationCallback = (msg, cert, chain, errs) => true
		});
		private static volatile bool HaveError = false;

		// Mẫu dữ liệu status trả về
		class RunStatus
		{
			public string Status { get; set; }        // e.g. STATUS_COMPLETED, STATUS_IN_PROGRESS
			public string Result { get; set; }        // e.g. SUCCESS, FAILURE
			public int TotalCount { get; set; }
			public int PassedCount { get; set; }
		}

		static int Main(string[] args)
		{
			try
			{
				Console.OutputEncoding = Encoding.UTF8;
				Console.InputEncoding = Encoding.UTF8;
				var cfg = Config.Load();
				Info("Thời gian bắt đầu: " + DateTime.Now);
				if (cfg.ExecutionIds.Count == 0)
				{
					MarkError("Không có testplan nào được cài đặt để thực hiện.");
					return 1;
				}
				//else if (cfg.CorrespondIds.Count > 0 && cfg.ExecutionIds.Count != cfg.CorrespondIds.Count)
				//{
				//	MarkError("Số lượng Testplan thực hiện và số lượng Testplan ở môi trường tương ứng phải giống nhau");
				//	return 1;
				//}
				else if (cfg.MaxConcurrent < 0 || cfg.MaxConcurrent > 20)
				{
					MarkError("Số lượng testplan tối đa chạy song song (MaxConcurrent) phải nằm trong khoảng 1-20.");
					return 1;
				}
				else if (cfg.WaitTimeSeconds < 10)
				{
					MarkError("Khoảng thời gian chờ tối thiểu là 10 giây.");
					return 1;
				}

				Header("Bắt đầu quá trình chạy Kiểm thử tự động...");
				Info("=========  THÔNG SỐ  =========");
				Info($"[*] Testplan thực thi: {string.Join(",", cfg.ExecutionIds)}");
				Info($"[*] Testplan tương ứng: {string.Join(",", cfg.CorrespondIds)}");
				Info($"[*] Website thực hiện: {cfg.TsDomain}");
				Info($"[*] Đường dẫn lưu trữ file báo cáo: {cfg.StorePath}");
				Info($"[*] Đường dẫn xem báo cáo: {cfg.StoreUrl}");
				Info($"[*] Thời gian chờ: {cfg.WaitTimeSeconds}s");
				Info($"[*] Số testplan tối đa có thể chạy song song: {cfg.MaxConcurrent}");
				Info($"[*] Tổng số testplan thực thi: {cfg.ExecutionIds.Count}");
				Console.WriteLine();

				// Chuẩn bị HttpClient header
				http.DefaultRequestHeaders.Accept.Clear();
				http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
				http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);

				// Tạo thư mục reports
				Directory.CreateDirectory(cfg.ReportFolderPath);

				// Semaphore giới hạn song song
				var sem = new SemaphoreSlim(cfg.MaxConcurrent, cfg.MaxConcurrent);
				var tasks = new List<Task>();

				int index = 0;
				foreach (var testPlanId in cfg.ExecutionIds)
				{
					string correspond_id = "0";
					try
					{
						correspond_id = cfg.CorrespondIds[index];
					}
					catch (Exception)
					{
					}
					
					index++;
					tasks.Add(RunOneAsync(sem, cfg, testPlanId, correspond_id, index, cfg.ExecutionIds.Count));
				}

				Task.WhenAll(tasks).GetAwaiter().GetResult();
				WarnLine("Chạy hoàn tất lúc: " + DateTime.Now);
				SuccessLine($"===================== TỔNG KẾT =======================================================");
				InfoLine($"TOTAL		: [{_FAIL_LIST.Count + _NOT_EXECUTE_LIST.Count + _SUCCESS_LIST.Count}] TESTPLAN - - - ");
				InfoLine($"PASSED		: [{_SUCCESS_LIST.Count}] TESTPLAN");
				InfoLine($"NOT EXECUTED : [{_NOT_EXECUTE_LIST.Count}] TESTPLAN");
				InfoLine($"FAILED		: [{_FAIL_LIST.Count}] TESTPLAN");
				InfoLine($"===================== CHI TIẾT ==============================================================");
				SuccessLine($"===================== DANH SÁCH PASSED ==============================================================");
				int stt = 0;
				foreach (var item in _SUCCESS_LIST)
				{
					stt++;
					SuccessLine($"{stt}. " + item);
				}
				stt = 0;
				WarnLine($"===================== DANH SÁCH NOT EXECUTED ==============================================================");
				foreach (var item in _NOT_EXECUTE_LIST)
				{
					stt++;
					WarnLine($"{stt}. " + item);
				}
				stt = 0;
				WarnLine($"===================== DANH SÁCH FAILED ==============================================================");
				foreach (var item in _FAIL_DIC)
				{
					stt++;
					MarkError($"{stt}. " + item.Value);
				}
				SuccessLine($"[{DateTime.Now}] HOÀN TẤT và KẾT THÚC");
				return HaveError ? 1 : 0;
			}
			catch (Exception ex)
			{
				Error("Fatal error", ex);
				return 1;
			}
			finally
			{
				http.Dispose();
			}
		}

		private static async Task RunOneAsync(SemaphoreSlim sem, Config cfg, string testPlanId, string correspond_id, int ordinal, int total)
		{
			await sem.WaitAsync().ConfigureAwait(false);
			try
			{
				// Reset biến trạng thái giống :ResetVar
				var status = new RunStatus { Status = "INIT", Result = "", TotalCount = 0, PassedCount = 0 };

				// 1) Trigger Test Plan -> lấy executionResultId
				var execId = await TriggerTestPlanAsync(cfg, testPlanId);
				if (string.IsNullOrWhiteSpace(execId) || execId == "null")
				{
					MarkError($"[{DateTime.Now}][{testPlanId}] EXECUTION_ID không tồn tại.");
					return;
				}

				WarnLine($"[{DateTime.Now}][{execId}] Bắt đầu thực thi TestPlan {testPlanId}  ({ordinal}/{total})");

				// 2) Polling :CheckStatus
				while (true)
				{
					var st = await GetStatusAsync(cfg, execId);
					if (st == null)
					{
						MarkError($"[{DateTime.Now}][{execId}] Không thể lấy được trạng thái thực thi TestPlan.");
						break;
					}

					status = st;

					if (!string.Equals(status.Status, "STATUS_COMPLETED", StringComparison.OrdinalIgnoreCase))
					{
						if (status.TotalCount == 0)
						{
							MarkError($"[{DateTime.Now}][{execId}] Xảy ra lỗi khi thực hiện TestPlan.");
							break;
						}

						InfoLine($"[{DateTime.Now}][{execId}] Status: {status.Status}; Result: {status.Result}; Total passed: {status.PassedCount}/{status.TotalCount}");
						await Task.Delay(TimeSpan.FromSeconds(cfg.WaitTimeSeconds)).ConfigureAwait(false);
						continue;
					}
					break;
				}

				if (string.Equals(status.Result, "FAILURE", StringComparison.OrdinalIgnoreCase))
				{
					_FAIL_DIC.TryAdd(execId, $"URL: {cfg.ReportRunRootUrl.TrimEnd('/')}/{execId} ({status.PassedCount}/{status.TotalCount})");
				}
				// 3) Export report :GenReport
				var fname = $"junit-report-{execId}.xml.txt";
				var reportPath = Path.Combine(cfg.ReportFolderPath, fname);

				//await GetFailureDetail(cfg, execId, testPlanId, correspond_id, reportPath);

				//WarnLine($"[{DateTime.Now}][{execId}] File báo cáo: {cfg.StoreUrl.TrimEnd('/')}/{fname}");
				WarnLine($"[{DateTime.Now}][{execId}] Xem kết quả chạy tại: {cfg.ReportRunRootUrl.TrimEnd('/')}/{execId}");
				WarnLine($"[{DateTime.Now}][{execId}] Status: {status.Status}; Result: {status.Result}; Total passed: {status.PassedCount}/{status.TotalCount}");

				if (string.Equals(status.Result, "FAILURE", StringComparison.OrdinalIgnoreCase))
				{
					MarkError($"[{execId}] TESTPLAN FAILED.");
					_FAIL_LIST.Add($"[{DateTime.Now}] [FAILED] [{execId}] URL: {cfg.ReportRunRootUrl.TrimEnd('/')}/{execId} ({status.PassedCount}/{status.TotalCount})");
				}
				else if (string.Equals(status.Result, "NOT_EXECUTED", StringComparison.OrdinalIgnoreCase))
				{
					MarkError($"[{execId}] Testcase Not Execute.");
					_NOT_EXECUTE_LIST.Add($"[{DateTime.Now}] [NOT_EXECUTED] [{execId}] URL: {cfg.ReportRunRootUrl.TrimEnd('/')}/{execId} ({status.PassedCount}/{status.TotalCount})");
				}
				else
				{
					SuccessLine($"[{execId}] Test cases passed");
					_SUCCESS_LIST.Add($"[{DateTime.Now}] [PASSED] [{execId}] URL: {cfg.ReportRunRootUrl.TrimEnd('/')}/{execId} ({status.PassedCount}/{status.TotalCount})");
				}
			}
			catch (Exception ex)
			{
				MarkError($"[{testPlanId}] Xảy ra lỗi err: {ex.Message}");
			}
			finally
			{
				Console.WriteLine();
				sem.Release();
			}
		}

		private static async Task<string> TriggerTestPlanAsync(Config cfg, string testPlanId)
		{
			var url = $"{Config.TrimEndSlash(cfg.TsDomain)}/api/v1/test_plan_results";
			var body = new { testPlanId = testPlanId };
			var json = JsonConvert.SerializeObject(body);

			InfoLine($"[{testPlanId}] Khởi chạy TestPlan id: {testPlanId}");

			using (var req = new HttpRequestMessage(HttpMethod.Post, url))
			{
				req.Content = new StringContent(json, Encoding.UTF8, "application/json");
				req.Headers.Accept.Clear();
				req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

				using (var res = await http.SendAsync(req).ConfigureAwait(false))
				{
					var content = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
					if (!res.IsSuccessStatusCode)
					{
						MarkError($"[{testPlanId}] Khởi chạy thất bại {(int)res.StatusCode}: {content}");
						return null;
					}

					try
					{
						var obj = JObject.Parse(content);
						var id = obj["id"]?.ToString();
						return id;
					}
					catch (Exception ex)
					{
						MarkError($"[{testPlanId}] Không thể khởi chạy, lỗi: {ex.Message}");
						return null;
					}
				}
			}
		}

		private static async Task<RunStatus> GetStatusAsync(Config cfg, string execId)
		{
			var url = $"{Config.TrimEndSlash(cfg.TsDomain)}/api/v1/test_plan_results/{execId}";
			using (var req = new HttpRequestMessage(HttpMethod.Get, url))
			{
				req.Headers.Accept.Clear();
				req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

				using (var res = await http.SendAsync(req).ConfigureAwait(false))
				{
					var content = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
					if (!res.IsSuccessStatusCode)
					{
						MarkError($"[{execId}] Lỗi kiểm tra trạng thái thực thi {(int)res.StatusCode}: {content}");
						return null;
					}

					try
					{
						var obj = JObject.Parse(content);
						return new RunStatus
						{
							Status = obj["status"]?.ToString() ?? "",
							Result = obj["result"]?.ToString() ?? "",
							TotalCount = obj["total_count"]?.Value<int?>() ?? 0,
							PassedCount = obj["passed_count"]?.Value<int?>() ?? 0
						};
					}
					catch (Exception ex)
					{
						MarkError($"[{execId}] Lỗi khi lấy trạng thái thực thi: {ex.Message}");
						return null;
					}
				}
			}
		}

		public static async Task GetFailureDetail(Config cfg, string execId, string testplanId, string correspond_id, string outPath)
		{

			if (_FAIL_DIC.ContainsKey(execId) && correspond_id != "0")
			{
				string failContent = _FAIL_DIC[execId];
				//var url = $"{Config.TrimEndSlash(cfg.TsDomain)}/api/v1/reports/junit/{execId}";
				//using (var req = new HttpRequestMessage(HttpMethod.Get, url))
				//{
				//	req.Headers.Accept.Clear();
				//	req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

				//	using (var res = await http.SendAsync(req).ConfigureAwait(false))
				//	{
				//		var xmlResult = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
				//		if (res.IsSuccessStatusCode)
				//		{
				//			XmlSerializer serializer = new XmlSerializer(typeof(TestSuites));
				//			using (StringReader reader = new StringReader(xmlResult))
				//			{
				//				var result = (TestSuites)serializer.Deserialize(reader);

				//				var testplanName = result.TestSuiteList.First().Name.Split(new string[] { "||" }, StringSplitOptions.None)[0].Trim();
				//				failContent = $"[ID={testplanId}][Name={testplanName}] " + _FAIL_DIC[execId];
				//				failContent += $"\n\t- Danh sách testcase lỗi:";
				//				foreach (var suite in result.TestSuiteList)
				//				{
				//					foreach (var tc in suite.TestCases)
				//					{
				//						failContent += $"\n\t+ {tc.Name}";
				//					}
				//				}
				//			}
				//		}
				//	}
				//}


				var urlLastResult = $"{Config.TrimEndSlash(cfg.TsDomain)}/api/v1/test_plan_results/{correspond_id}/last-result";
				using (var req = new HttpRequestMessage(HttpMethod.Get, urlLastResult))
				{
					req.Headers.Accept.Clear();
					// Accept XML như .bat
					req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

					using (var res = await http.SendAsync(req).ConfigureAwait(false))
					{
						var xmlResult = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
						if (res.IsSuccessStatusCode)
						{
							string wrappedXml = xmlResult.Replace("<>", "<root>").Replace("</>", "</root>");
							var doc = XDocument.Parse(wrappedXml);

							string name = doc.Root.Element("name")?.Value;
							string result = doc.Root.Element("result")?.Value;
							failContent += $"\n\t- Testplan tương ứng: ID= {correspond_id}, Name={name}, STATUS={result}, URL={Config.TrimEndSlash(cfg.TsDomain)}/ui/td/plans/{correspond_id}/details";
						}
					}
				}
				_FAIL_DIC[execId] = failContent;
			}
		}

		//public static async Task<bool> DownloadReportAsync2(Config cfg, string execId, string outPath)
		//{
		//	if (_FAIL_DIC.ContainsKey(execId))
		//	{
		//		// Đảm bảo thư mục tồn tại (theo logic .bat: tạo ...\reports nếu chưa có)
		//		Directory.CreateDirectory(Path.GetDirectoryName(outPath));

		//		var url = $"{Config.TrimEndSlash(cfg.TsDomain)}/api/v1/test_plan_results/359/last-result";
		//		using (var req = new HttpRequestMessage(HttpMethod.Get, url))
		//		{
		//			req.Headers.Accept.Clear();
		//			// Accept XML như .bat
		//			req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

		//			using (var res = await http.SendAsync(req).ConfigureAwait(false))
		//			{
		//				var xmlResult = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
		//				if (res.IsSuccessStatusCode)
		//				{
		//					XmlSerializer serializer = new XmlSerializer(typeof(TestSuites));
		//					using (StringReader reader = new StringReader(xmlResult))
		//					{
		//						var result = (TestSuites)serializer.Deserialize(reader);

		//						var testplanName = result.TestSuiteList.First().Name.Split(new string[] { "||" }, StringSplitOptions.None)[0].Trim();
		//						string failContent = $"[{testplanName}] " + (_FAIL_DIC.ContainsKey(execId) ? _FAIL_DIC[execId] : "");
		//						failContent += $"\n\tTestcase failures:";
		//						foreach (var suite in result.TestSuiteList)
		//						{
		//							foreach (var tc in suite.TestCases)
		//							{
		//								failContent += $"\n\t-Name: {tc.Name}";
		//							}
		//						}
		//						_FAIL_DIC[execId] = failContent;
		//					}

		//					using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None))
		//					{
		//						await res.Content.CopyToAsync(fs).ConfigureAwait(false);
		//					}
		//					return File.Exists(outPath);
		//				}
		//			}
		//		}
		//	}
		//	return false;
		//}

		// ====== Helpers in/ra màu & lỗi ======

		private static void Header(string message)
		{
			WriteLine(message, "green");
		}

		private static void Info(string message) => Console.WriteLine(message);
		private static void InfoLine(string message) => Console.WriteLine(message);

		private static void WarnLine(string message)
		{
			WriteLine(message, "yellow");
		}

		private static void SuccessLine(string message)
		{
			WriteLine(message, "green");
		}

		private static void Error(string intro, Exception ex)
		{
			WriteLine($"{intro}: {ex.Message}", "red");
			WriteLine(ex.ToString(), "red");
			HaveError = true;
		}

		private static void MarkError(string message)
		{
			WriteLine(message, "red");
			HaveError = true;
		}

		public static void WriteLine(string message, string colorName = "")
		{
			string colorCode = "97";
			if (!string.IsNullOrEmpty(colorName))
			{
				if (colorName == "red")
					colorCode = "91";
				if (colorName == "yellow")
					colorCode = "93";
				if (colorName == "green")
					colorCode = "92";
			}
			// colorCode ví dụ: 91=đỏ, 92=xanh lá, 93=vàng, 95=tím
			Console.WriteLine($"\u001b[{colorCode}m{message}{RESET}");
		}
	}
}
