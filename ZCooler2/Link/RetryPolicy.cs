namespace ZCooler;

internal sealed class RetryPolicy
{
    public int Failures {get;private set;}
    public int? Next(bool verified,bool limited)
    {
        // 已验证连接的掉线不是一次建链失败。
        Failures=verified?0:System.Math.Min(6,Failures+1);
        return Failures switch {0 or 1=>2,2=>5,3=>10,4 or 5=>30,_=>limited?null:120};
    }
}
