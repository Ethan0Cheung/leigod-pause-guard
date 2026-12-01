using System;
namespace LeigodShutdownGuard {
public static class PauseVerification {
    // Counter pixels are intentionally excluded: the same sampled rectangle
    // includes an animated gift icon on some client layouts and DPI settings.
    public static bool ClientControlRemainsPaused(NativeClient.Visual first,NativeClient.Visual second){
        return first!=null&&second!=null&&first.Paused&&second.Paused&&!first.Active&&!second.Active;
    }
    public static Outcome Evaluate(int serverFirst,int serverSecond,NativeClient.Visual first,NativeClient.Visual second){
        if(serverFirst!=1||serverSecond!=1)return new Outcome{Success=false,State="server-not-confirmed",Detail="雷神服务器未连续两次确认暂停，已停止安装。P01（"+serverFirst+"/"+serverSecond+"）"};
        if((first!=null&&first.Active)||(second!=null&&second.Active))return new Outcome{Success=false,State="client-still-active",Detail="雷神客户端仍显示正在计时，已停止安装。P02"};
        if(!ClientControlRemainsPaused(first,second))return new Outcome{Success=false,State="client-control-unreadable",Detail="无法持续识别雷神暂停按钮，已停止安装。P03"};
        return new Outcome{Success=true,State="paused-server-and-control",Detail="服务器连续两次确认暂停，客户端按钮持续显示暂停状态。"};
    }
}
}
