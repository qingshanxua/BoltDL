// 界面文字：全部取自原版简体中文语言包 Languages/idm_chn2.lng（按控件 / 字符串 ID 对应），
// 注释里的数字就是原版 ID。
// 少数原版语言包里没有的（标题等）单独注明。

namespace BoltDL.Gui;

internal static class T
{
    public const string AppTitle = "BoltDL";                 // 主窗口标题

    // ── 主窗口 ──
    public const string Categories = "分类";                    // 1281
    public const string ColName = "文件名";                     // 20370
    public const string ColQ = "Q";                             // 20369
    public const string ColSize = "大小";                       // 20372
    public const string ColStatus = "状态";                     // 20371
    public const string ColTimeLeft = "剩余时间";               // 20373
    public const string ColRate = "传输速度";                   // 20374
    public const string ColLastTry = "最后连接时间";            // 20504
    public const string ColDesc = "描述";                       // 20375

    // 工具栏
    public const string TbAdd = "新建任务";                     // 20376
    public const string TbResume = "继续";                      // 20377
    public const string TbStop = "停止";                        // 20378
    public const string TbStopAll = "全部停止";                 // 20379
    public const string TbDelete = "删除任务";                  // 20380
    public const string TbDeleteAll = "删除全部";               // 20446
    public const string TbOptions = "选项";                     // 20381
    public const string TbScheduler = "计划任务";               // 20382
    public const string TbStartQueue = "开始队列";              // 20358
    public const string TbStopQueue = "停止队列";               // 20359
    public const string TbGrabber = "站点抓取";                 // 20574
    public const string TbTellFriend = "告诉朋友";              // 20383
    public const string TipResume = "继续下载选中的文件";       // t32790
    public const string TipStop = "停止下载选中的文件";         // t32791
    public const string TipStopAll = "停止全部的下载任务";      // t32792
    public const string TipDelete = "从列表中删除选中的任务";   // t32793
    public const string TipDeleteAll = "从列表中删除全部已完成的任务"; // t32794
    public const string TipOptions = "修改浏览器/系统集成、文件类型、代理服务器、密码和其它设置"; // t32795
    public const string TipScheduler = "计划任务及下载队列";    // t32798
    public const string TipTellFriend = "通过电子邮件向朋友推荐 BoltDL"; // t32788

    // 分类树
    public const string CatAll = "全部任务";                    // 20258
    public const string CatUnfinished = "未完成";               // 20259
    public const string CatFinished = "已完成";                 // 20260
    public const string CatQueues = "队列";                     // 20783
    public const string CatMainQueue = "主下载队列";
    public const string CatCompressed = "压缩文件";             // 20508
    public const string CatDocuments = "文档";                  // 20265
    public const string CatMusic = "音乐";                      // 20262
    public const string CatPrograms = "程序";                   // 20261
    public const string CatVideo = "视频";                      // 20263
    public const string CatGeneral = "常规";                    // 20279

    // 菜单（m 前缀为顶层菜单）
    public const string MTasks = "任务(&T)";                    // m32771
    public const string MFile = "文件(&F)";                     // m32774
    public const string MDownloads = "下载(&D)";                // m32778
    public const string MView = "查看(&V)";                     // m32825
    public const string MHelp = "帮助(&H)";                     // m57670
    public const string MiAddNew = "添加任务(&N)";              // 32771
    public const string MiAddBatch = "添加批量任务";            // 34024
    public const string MiAddBatchClip = "从剪贴板中添加批量下载(&C)"; // 34036
    public const string MiGrabber = "运行站点抓取";             // 33010
    public const string MiDropTarget = "显示悬浮窗";            // 32809
    public const string MiExport = "导出";
    public const string MiExportEf2 = "导出为“BoltDL 导出文件”";   // 32821
    public const string MiExportTxt = "导出为文本文件";         // 32823
    public const string MiImport = "导入";
    public const string MiImportEf2 = "从 EF2 列表文件导入";   // 32816
    public const string MiImportTxt = "从文本文件导入";         // 32818
    public const string MiExit = "退出(&E)";                    // 32772
    public const string MiStopDownload = "停止下载";            // 32774
    public const string MiRemove = "移除";                      // 32775
    public const string MiDownloadNow = "开始下载";             // 32776
    public const string MiRedownload = "重新下载";              // 33009
    public const string MiPauseAll = "全部暂停";                // 32778
    public const string MiStopAll = "全部停止";                 // 32779
    public const string MiDeleteAllCompleted = "删除全部已完成的任务"; // 32794
    public const string MiFind = "查找 (Ctrl-F)";               // 34040
    public const string MiFindNext = "查找下一个 (F3)";         // 34041
    public const string MiScheduler = "计划任务";               // 32801
    public const string MiStartQueue = "开始队列";              // m34026
    public const string MiStopQueue = "停止队列";               // m34028
    public const string MiSpeedLimiter = "速度限制";            // 365
    public const string MiTurnOn = "启用";                      // 34033
    public const string MiTurnOff = "关闭";                     // 34034
    public const string MiSettings = "设置...";                 // 34035
    public const string MiOptions = "选项";                     // 32781
    public const string MiHideCategories = "隐藏分类";          // 32825
    public const string MiArrange = "排列文件";                 // m32828
    public const string MiByOrder = "按添加时间";               // 32828
    public const string MiByName = "按文件名称";                // 32830
    public const string MiBySize = "按文件大小";                // 32832
    public const string MiByStatus = "按文件状态";              // 32834
    public const string MiByTimeLeft = "按剩余时间";            // 32836
    public const string MiByRate = "按传输速度";                // 32838
    public const string MiByLastTry = "按最后连接时间";         // 33006
    public const string MiByDesc = "按文件描述";                // 32840
    public const string MiToolbar = "工具栏";
    public const string MiCustomizeToolbar = "自定义工具栏..."; // 33001
    public const string MiLargeButtons = "大型按钮";            // 34011
    public const string MiSmallButtons = "小型按钮";            // 34010
    public const string MiHelpContents = "帮助内容";            // 57670
    public const string MiTutorials = "教程";                   // 32811
    public const string MiTipOfDay = "每日提示...";             // 106
    public const string MiHomePage = "BoltDL 主页";                // 32813
    public const string MiSupport = "项目反馈与支持";            // 32784
    public const string MiCheckUpdates = "检查更新...";         // 32787
    public const string MiAbout = "关于 BoltDL";
    public const string MiOpen = "打开";                        // 1164
    public const string MiOpenWith = "打开方式...";             // 1639
    public const string MiOpenFolder = "打开文件夹";            // 1606
    public const string MiProperties = "属性";

    // ── 下载文件信息（IDD 130）──
    public const string InfoTitle = "下载文件信息";             // 130
    public const string InfoUrl = "URL";                        // 1277（原版中文仍为 URL）
    public const string InfoCategory = "分类";                  // 1297
    public const string InfoSaveAs = "另存为";                  // 1296
    public const string InfoRemember = "记住此路径用于“{0}”分类"; // 1609（语言包无此条，按英文原文译）
    public const string InfoDesc = "描述";                      // 1298
    public const string InfoPreview = "预览";                   // 1173
    public const string InfoStart = "开始下载(&S)";             // 1006
    public const string InfoLater = "稍后下载(&L)";             // 1004
    public const string Cancel = "取消(&C)";                    // 1080

    // ── 下载进度（IDD 103 / 363 / 364 / 365）──
    public const string ProgressTitle = "下载进度";             // 103
    public const string TabStatus = "下载状态";                 // 363
    public const string TabLimiter = "速度限制";                // 365
    public const string TabCompletion = "下载完成选项";         // 364
    public const string PStatus = "下载状态：";                 // 1299
    public const string PFileSize = "文件大小";                 // 1300
    public const string PDownloaded = "已经下载";               // 1301
    public const string PRate = "传输速度";                     // 1302
    public const string PTimeLeft = "剩余时间";                 // 1303
    public const string PResume = "能否续传";                   // 1304
    public const string PUnknown = "(未知)";                    // 1154
    public const string PConnecting = "正在连接...";            // 1030
    public const string PReceiving = "正在接收数据...";         // 20087
    public const string PReceivingInfo = "正在接收文件信息..."; // 20094
    public const string PHideDetails = "<< 隐藏细节";           // 1178
    public const string PShowDetails = "显示细节 >>";
    public const string PPause = "暂停";                        // 1158
    public const string PResumeBtn = "继续";                    // 20377
    public const string PCancel = "取消";                       // 2
    public const string PConnHeader = "各线程的起始位置以及下载进度"; // 1305
    public const string PColN = "N.";
    public const string PColDownloaded = "已下载";              // 1582
    public const string PColInfo = "信息";
    public const string PYes = "是";
    public const string PNo = "否";
    public const string LUse = "使用速度限制";                  // 1707
    public const string LMax = "最大下载速度:";                 // 1763
    public const string LUnit = "KB/秒";                        // 1709
    public const string LRemember = "暂停/继续下载时仍使用当前的速度限制设置"; // 1765
    public const string HideTab = "隐藏窗口";                   // 1772
    public const string CSaveTo = "保存到：";                   // 1323
    public const string CShowComplete = "显示下载完成对话框";   // 1236
    public const string CPower = "电源选项";
    public const string CHangUp = "下载完成后断开连接";         // 1227
    public const string CExit = "完成后退出 BoltDL";               // 1271
    public const string CShutdown = "完成后关闭计算机";         // 1228
    public const string CForce = "强制终止进程";                // 1235

    // ── 下载完成（IDD 286）──
    public const string DoneTitle = "下载完成";                 // 20694
    public const string DoneText = "下载完成";                  // 20246
    public const string DoneBytes = "已下载 {0} ({1:N0} 字节)"; // 20691
    public const string DoneAddress = "地址";                   // 1610
    public const string DoneSavedAs = "文件另存为";             // 1611
    public const string DoneOpen = "打开";                      // 1164
    public const string DoneOpenWith = "打开方式...";           // 1639
    public const string DoneOpenFolder = "打开文件夹";          // 1606
    public const string DoneClose = "关闭";                     // 1079
    public const string DoneDontShow = "不再显示该对话框";      // 1607

    // ── 添加任务（IDD 135 "Enter new address to download"）──
    public const string AddTitle = "输入新的下载地址";          // 语言包无此条，按英文原文译
    public const string AddAddress = "地址";                    // 1617
    public const string AddAuth = "使用授权(&A)";               // 1182
    public const string AddLogin = "用户名";                    // 1184
    public const string AddPassword = "密码";                   // 1186
    public const string Ok = "确定(&K)";                        // 1022

    // ── 状态列 ──
    public const string StComplete = "完成";                    // 20410
    public const string StError = "错误";                       // 20387
    public const string StStopped = "已停止";                   // 20614
    public const string StQueued = "";                          // 未开始：原版留空

    // ── 选项配置（IDD 139 / 140 / 141 / 143 / 145）──
    public const string OptTitle = "BoltDL 配置"; // 20055
    public const string OptTabGeneral = "常规";                 // 139
    public const string OptTabSaveTo = "保存到";                // 143
    public const string OptTabDownloads = "下载";               // 20400
    public const string OptTabConnection = "连接";              // 141
    public const string OptTabProxy = "代理服务器";             // 140
    public const string OptTabSiteLogins = "站点登录";          // 145
    public const string OptLaunchStartup = "系统启动时运行 BoltDL"; // 1056
    public const string OptMonitorClip = "监视剪贴板中的下载链接地址并自动开始下载"; // 1061
    public const string OptAdvIntegration = "已启用高级浏览器集成"; // 1865
    public const string OptCaptureBrowsers = "捕获以下浏览器的下载行为："; // 1751
    public const string OptDefaultMaxConn = "默认最大连接数";    // 1350
    public const string OptTempDir = "临时文件夹";              // 1138

    // ── 计划任务与队列（IDD 308 / 306 / 307 / 310）──
    public const string SchTitle = "计划任务";                  // 308
    public const string SchQueues = "队列";                     // 1684
    public const string SchTabSchedule = "计划任务";            // 306
    public const string SchTabFiles = "队列中的文件";           // 307
    public const string SchNewQueue = "新建队列(&N)";           // 1675
    public const string SchDeleteQueue = "删除(&D)";            // 1678
    public const string SchStartNow = "开始(&S)";               // 1232
    public const string SchStop = "停止(&T)";                   // 1233
    public const string SchApply = "应用(&A)";                  // 1089
    public const string SchClose = "关闭(&C)";                  // 1079
    public const string SchStartOnStartup = "BoltDL 启动时自动开始下载"; // 1729
    public const string SchStartAt = "开始下载时间";            // 1218
    public const string SchStopAt = "停止下载时间";             // 1225
    public const string SchRetries = "每个文件下载失败后的重试次数："; // 1680
    public const string SchConcurrentPrefix = "同时下载";       // 1333
    public const string SchConcurrentSuffix = "个文件";         // 1335
    public const string SchEnterQueueName = "输入队列名称";     // 310
    public const string SchEnterQueuePrompt = "请输入将显示在队列列表中的新队列名称"; // 1686

    // ── 站点抓取（IDD 238 / 257 / 240 / 241）──
    public const string GrabTitle = "BoltDL 站点抓取";             // 241
    public const string GrabProjName = "抓取项目名称";          // 1414
    public const string GrabStartAddr = "起始页面/地址";        // 1510
    public const string GrabTemplate = "项目模板";              // 1511
    public const string GrabBack = "< 上一步";                  // 1429
    public const string GrabNext = "下一步 >";                  // 1430
    public const string GrabClose = "关闭";                     // 1079
}
