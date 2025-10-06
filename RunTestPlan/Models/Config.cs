using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RunTestPlan.Models
{
	public class Config
	{
		public string ApiKey { get; set; }
		public List<string> ExecutionIds { get; set; }
		public List<string> CorrespondIds { get; set; }
		public int WaitTimeSeconds { get; set; }
		public string TsDomain { get; set; }                      // https://local.testsigmaos.com
		public string StoreUrl { get; set; }                      // http://10.100.110.114:8080/reports
		public string StorePath { get; set; }                     // C:\Users\...\Downloads
		public int MaxConcurrent { get; set; }
		public string ReportFolderPath => Path.Combine(StorePath, "reports");
		public string ReportRunRootUrl => $"{TrimEndSlash(TsDomain)}/ui/td/runs";

		public static Config Load()
		{
			string Get(string key, string def)
			{
				var v = Environment.GetEnvironmentVariable(key);
				return string.IsNullOrWhiteSpace(v) ? def : v;
			}

			//var execIdsRaw = Get("EXECUTION_IDS", "3633 3660 3635 3195 3215 3197 3216 3217 3194 3196 3228 3237 3189 3235 3236 3219 2431");
			var execIdsRaw = Get("EXECUTION_IDS", "359");
			var ids = execIdsRaw
				.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(s => s.Trim())
				.ToList();

			var correspondIdsRaw = Get("CORRESPOND_IDS", "359");
			var correspondIds = correspondIdsRaw
				.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(s => s.Trim())
				.ToList();

			int maxConcurrent = IntParse(Get("MAX_CONCURRENT", $"{ids.Count}"), 10);
			return new Config
			{
				//ApiKey = Get("API_KEY", "512df2d1bdc24274a0f7803793a2bb8d"),
				ApiKey = Get("API_KEY", "cd8f057f39d04b1c8e516cb2be057b5c"),//local
				ExecutionIds = ids,
				CorrespondIds = correspondIds,
				WaitTimeSeconds = IntParse(Get("WAIT_TIME", "30"), 30),
				//TsDomain = Get("TS_DOMAIN", "https://local.testsigmaos.com"),
				TsDomain = Get("TS_DOMAIN", "http://localhost"),//local
				StoreUrl = Get("STORE_URL", "http://10.100.110.114:8080/reports"),
				StorePath = Get("STORE_PATH", @"C:\Users\Admin\Downloads"),
				MaxConcurrent = maxConcurrent,
			};
		}

		private static int IntParse(string s, int def)
			=> int.TryParse(s, out var v) ? v : def;

		public static string TrimEndSlash(string url)
			=> url != null ? url.TrimEnd('/') : url;
	}
}
