using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NG_bear.core.Services
{
    public class GreetingService : IGreetingService
    {
        public string GetGreeting()
        {
        return "Hello from DI!";
        }
}
}
