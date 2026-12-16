using System;
using LaserCore;

namespace LaserTestConsole
{
    internal class Program
    {
        private static void Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(LaserCoreSelfTest.Run());
            Console.WriteLine(LaserSolverSelfTest.Run());
            Console.WriteLine(LaserStageSelfTest.Run());
            Console.WriteLine("끝. 아무 키나 누르십시오.");
            Console.ReadKey();
        }
    }
}
