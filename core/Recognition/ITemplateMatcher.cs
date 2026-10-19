using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NG_bear.core.Recognition
{
    public interface ITemplateMatcher
    {
        MatchResult Find(Mat bigImage, Mat templateImage);
    }
}
