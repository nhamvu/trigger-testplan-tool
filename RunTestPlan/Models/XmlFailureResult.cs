using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Serialization;

namespace RunTestPlan.Models
{
	[XmlRoot("testsuites")]
	public class TestSuites
	{
		[XmlElement("testsuite")]
		public List<TestSuite> TestSuiteList { get; set; }
	}

	public class TestSuite
	{
		[XmlAttribute("name")]
		public string Name { get; set; }

		[XmlAttribute("timestamp")]
		public string Timestamp { get; set; }

		[XmlAttribute("tests")]
		public int Tests { get; set; }

		[XmlAttribute("failures")]
		public int Failures { get; set; }

		[XmlAttribute("errors")]
		public int Errors { get; set; }

		[XmlAttribute("time")]
		public string Time { get; set; }

		[XmlArray("properties")]
		[XmlArrayItem("property")]
		public List<Property> Properties { get; set; }

		[XmlElement("testcase")]
		public List<TestCase> TestCases { get; set; }

		[XmlElement("system-out")]
		public string SystemOut { get; set; }
	}

	public class Property
	{
		[XmlAttribute("name")]
		public string Name { get; set; }

		[XmlAttribute("value")]
		public string Value { get; set; }
	}

	public class TestCase
	{
		[XmlAttribute("name")]
		public string Name { get; set; }

		[XmlAttribute("classname")]
		public string ClassName { get; set; }

		[XmlAttribute("time")]
		public string Time { get; set; }

		[XmlElement("failure")]
		public string Failure { get; set; }
	}
}
