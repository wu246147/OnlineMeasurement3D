#define GW

using BaslerCamera;
using HalconDotNet;
using HslCommunication;
using OnlineMeasurement.IO;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using System.Xml.Serialization;

namespace OnlineMeasurement
{
    enum PLC_Type
    {
        Melsec = 0,
        Toyota = 1,
    }

    enum Robot_Type
    {
        Kuka = 0,
        Kawasaki = 1,
    }



    public partial class FormRun : Form
    {
        Thread mainThread = null;
        // 界面线程、主线程和两侧机器人任务共享停止标志。
        volatile bool stop = true;
        volatile bool robotStop = false;

        // 包含首次写入，只有读回成功但值不一致时才允许再次写入。
        private const int PlcWriteMaxAttempts = 5;

        System.Timers.Timer alive = new System.Timers.Timer();
        //private OmronFinsNet omronFinsNet = null;
        //private MelsecMcNet plc = null;

        PLC_Type pLC_Type = PLC_Type.Melsec;
        private IHsl plc = null;

        


        SerialPort sp = new SerialPort();
        Dictionary<int, string> 车型号转名称 = new Dictionary<int, string>();
        List<string> 车型参数排序key = new List<string>();
        Dictionary<string, Car> 车型参数 = new Dictionary<string, Car>();
        Dictionary<string, CamSetting> 相机参数 = new Dictionary<string, CamSetting>();
        Dictionary<string, BaslerCamera.Cam> 相机 = new Dictionary<string, BaslerCamera.Cam>();

        //机器人
        Robot_Type robot_Type = Robot_Type.Kuka;

        Dictionary<string, IRobot> robots = new Dictionary<string, IRobot>();

        //温漂工件

        bool isUseOLM = false;

        Dictionary<string, OLM> TempareCalib = new Dictionary<string, OLM>();

        OtherSet otherSet = new OtherSet();

        wSql sql = null;
        bool sqlEnable = false;
        bool 预载车型参数 = false;

        Color 原色 = Color.White;

        FormShow formShow = null;

        public Dictionary<string, Dictionary<string, IoAddress>> camIODict = new Dictionary<string, Dictionary<string, IoAddress>>();
        public FormRun()
        {

            if (!HslCommunication.Authorization.SetAuthorizationCode("0293fde5-6e7c-4c76-bacd-e3bdb0ee6187"))
            {
                System.Windows.Forms.MessageBox.Show("active failed");
            }

            InitializeComponent();

            //读取语言id
            GlobalVarAndFunc.ReadLanguageID();

            // PLC类型读取

            //机器人类型读取


#if GW
            Text += "（GW）";
#else
            Text += "（SR）";
#endif

            原色 = checkBoxLedL.BackColor;

            //            plc = new MelsecMcNet();
            //            plc.ConnectTimeOut = 2000;
            //#if GW
            //            plc.IpAddress = "192.168.26.230";//GW
            //#else
            //            omronFinsNet.IpAddress = "192.168.1.31";//SR
            //#endif
            //            plc.Port = 9600;
            //            //plc.DA2 = 0;
            //            plc.ByteTransform.DataFormat = HslCommunication.Core.DataFormat.CDAB;
            //            plc.ByteTransform.IsStringReverseByteWord = true;

            sp = new SerialPort();
            sp.PortName = "COM1";
            sp.BaudRate = 19200;
            sp.DataBits = 8;
            sp.StopBits = StopBits.One;
            sp.Parity = Parity.None;
            sp.WriteTimeout = 2000;
            sp.DataReceived += Sp_DataReceived;


            alive.Interval = 500;
            alive.AutoReset = true;
            alive.Elapsed += alive_Tick;

            switch (pLC_Type)
            {
                case PLC_Type.Melsec:
                    plc = new MelsecPlc();
                    break;
                case PLC_Type.Toyota:
                    plc = new ToyotaPlc();
                    break;
                default:
                    break;
            }

        }
        private void FormRun_Load(object sender, EventArgs e)
        {

            comboBox1.SelectedIndex = GlobalVarAndFunc.LANGUAGE_ID;
            GlobalVarAndFunc.SHOW_MESSAGE = true;

            buttonRun_Click(null, null);

        }
        private void Sp_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            SerialPort serialPort = (SerialPort)sender;
            string str = serialPort.ReadExisting();
            //ShowMessage("串口接收：" + str);
        }

        bool b = true;
        /// <summary>
        /// 在主流程运行期间读取 PLC 心跳并写入反值，用于维持上位机与 PLC 的运行状态交互。
        /// 使用现有执行标志限制重复处理，读写失败时将本次结果的错误码和错误信息写入运行日志。
        /// </summary>
        /// <param name="sender">触发心跳回调的定时器对象；本方法不读取该参数。</param>
        /// <param name="e">定时器事件参数；本方法不读取该参数。</param>
        /// <remarks>
        /// 由 System.Timers.Timer 在线程池线程上调用，同步通信和日志写入可能阻塞当前回调。
        /// 心跳写入沿用 iolock，执行标志和主流程状态沿用现有访问方式，本方法不提供完整的跨线程同步保证。
        /// PLC 连接由主流程管理，本方法不创建或关闭连接。
        /// </remarks>
        void alive_Tick(object sender, EventArgs e)
        {
            //非UI线程执行,且会并行执行
            if (b)//防止触发间隔小于执行时间造成信号紊乱与线程积累
            {
                b = false;
                if (mainThread != null && mainThread.IsAlive && !stop)
                {
                    var result = plc.ReadBool(camIODict["L"]["HeartBeat"].Address);
                    if (result.IsSuccess)
                    {
                        OperateResult writeResult;
                        lock (iolock)
                        {
                            writeResult = plc.Write(camIODict["L"]["HeartBeat"].Address, !result.Content);
                        }
                        if (!writeResult.IsSuccess)
                        {
                            ShowMessage($"心跳写入失败，错误码：{writeResult.ErrorCode}，错误信息：{writeResult.Message}", Color.Red);
                        }
                    }
                    else
                    {
                        ShowMessage($"心跳读取失败，错误码：{result.ErrorCode}，错误信息：{result.Message}", Color.Red);
                    }
                }
                b = true;
            }
        }
        private void buttonRun_Click(object sender, EventArgs e)
        {
            // 临时屏蔽
            //LicenseKey key = new LicenseKey();
            //string productID = textBoxTestNum.Text;
            //if (key.IsTrue(productID))
            //{
            RunState();
            //开启主流程
            if (mainThread == null || mainThread.ThreadState == ThreadState.Stopped)
            {
                mainThread = new Thread(MainThread);
                mainThread.Start();
                b = true;
            }
            //}
            //else
            //{
            //    MessageBox.Show(Resources.LanguageDic.License_error, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            //}

        }
        DateTime dateTimeNow = DateTime.Now;
        Task taskL = null;
        Task taskR = null;
        bool bAbort = false;
        bool bDry_mode = false;


        bool plcInit()
        {
            if (plc.Load())
            {
                ShowMessage($"plc {Resources.LanguageDic.para_load_success}");
            }
            else
            {
                ShowMessage($"plc {Resources.LanguageDic.para_load_fail}:{plc.ErrMsg}", Color.Red);
                this.BeginInvoke(new Action(() => { this.Activate(); }));
                return false;
            }
            if (plc.Open())
            {
                ShowMessage($"PLC{Resources.LanguageDic.connection_successful}");
            }
            else
            {
                ShowMessage($"PLC{Resources.LanguageDic.connection_failed}:" + plc.ErrMsg, Color.Red);
                this.BeginInvoke(new Action(() => { this.Activate(); }));
                return false;
            }

            //读取参数
            camIODict.Clear();
            string[] camPaths = Directory.GetDirectories("Data\\Cam");
            foreach (var item in camPaths)
            {
                Dictionary<string, IoAddress> ioDict = new Dictionary<string, IoAddress>();
                string name = Path.GetFileNameWithoutExtension(item);

                string paramPath = item + "\\IoParam.xml";
                if (File.Exists(paramPath))
                {
                    List<IoAddress> ios = new List<IoAddress>();
                    XmlSerializer xml = new XmlSerializer(ios.GetType());
                    using (FileStream stream = new FileStream(paramPath, FileMode.OpenOrCreate))
                    {
                        ios = (List<IoAddress>)xml.Deserialize(stream);
                    }
                    if (ios == null)
                    {
                        ShowMessage($"PLC IO {Resources.LanguageDic.para_load_fail}", Color.Red);
                        return false;
                    }
                    else
                    {
                        ioDict = ios.ToDictionary(n => { return n.IoName; });
                    }

                    camIODict.Add(name, ioDict);
                }
                else
                {
                    ShowMessage($"{paramPath} {Resources.LanguageDic.file_not_exist}", Color.Red);
                    return false;

                }

            }
            return true;

        }


        void plcClose()
        {
            if (plc.IsOpen)
            {
                plc?.Close();
            }
        }

        /// <summary>
        /// 执行在线检测主流程：加载参数并连接设备，等待 PLC 开始信号，启动左右两侧任务，
        /// 汇总检测数据并反馈结果；PLC 读写失败日志附带对应请求的错误码和错误信息。
        /// </summary>
        /// <remarks>
        /// 由专用主线程执行，会修改运行状态、操作 PLC 和数据库，并通过界面调度更新控件。
        /// 创建的两侧任务与心跳共用 PLC。对本流程中需要读回确认的输出，每个信号最多写入五次，
        /// 写入或读回返回失败时立即结束主流程，连续读回不一致达到上限时记录目标值和最后读回值后退出。
        /// 主流程异常记录到日志；退出时设置停止标志、停用心跳，等待存图线程和两侧任务结束，再关闭相机。
        /// 设备初始化、模型加载和文件访问可能耗时，调用方不得在界面线程上同步执行本方法。
        /// </remarks>
        void MainThread()
        {
            try
            {
                //加载参数
                车型号转名称.Clear();
                车型参数.Clear();
                车型参数排序key.Clear();
                if (预载车型参数)
                {
                    string[] carPaths = Directory.GetDirectories("Data\\Car");
                    foreach (var item in carPaths)
                    {
                        string dirName = Path.GetFileNameWithoutExtension(item);
                        string[] strings = dirName.Split('-');
                        if (strings.Length == 3 && int.TryParse(strings[0], out int 车型号) && int.TryParse(strings[1], out int 托盘号))
                        {
                            if (!车型号转名称.ContainsKey(车型号))
                            {
                                车型号转名称.Add(车型号, strings[2]);
                            }

                            Car car = new Car(dirName);
                            if (car.Load())
                            {
                                车型参数.Add($"{车型号}-{托盘号}", car);
                                车型参数排序key.Add($"{车型号}-{托盘号}");
                                ShowMessage($"{dirName}{Resources.LanguageDic.para_load_success}");
                            }
                            else
                            {
                                ShowMessage($"{dirName}{Resources.LanguageDic.para_load_fail}", Color.Red);
                            }
                        }
                    }
                }

                相机.Clear();
                相机参数.Clear();
                TempareCalib.Clear();
                robots.Clear();
                string[] camPaths = Directory.GetDirectories("Data\\Cam");
                foreach (var item in camPaths)
                {
                    string name = Path.GetFileNameWithoutExtension(item);
                    //相机
                    相机.Add(name, new BaslerCamera.Cam());

                    CamSetting camSetting = new CamSetting(name);
                    if (camSetting.Load(item))
                    {
                        相机参数.Add(name, camSetting);
                        ShowMessage($"{name}{Resources.LanguageDic.cam}{Resources.LanguageDic.para_load_success}");
                    }
                    else
                    {
                        ShowMessage($"{name}{Resources.LanguageDic.cam}{Resources.LanguageDic.para_load_fail}", Color.Red);
                    }

                    //机器人
                    IRobot robot ;
                    //默认库卡
                    robot = new KukaRobot();
                    switch (robot_Type)
                    {
                        case Robot_Type.Kuka:
                            robot = new KukaRobot();
                            break;

                        case Robot_Type.Kawasaki:
                            robot = new KawasakiRobot();
                            break;
                    }
                    robot.robotName = name;
                    robot.Load();
                    robots.Add(name, robot);

                    ShowMessage($"{name}{Resources.LanguageDic.cam} 机器人参数加载成功");

                    //温漂
                    OLM oLM = new OLM();
                    //机器人文件路径、机器人名（这里用L\R)、onnx模型路径
                    oLM.init("./Data/config/robot", name, "./Data/model.onnx");
                    TempareCalib.Add(name, oLM);
                    ShowMessage($"{name}{Resources.LanguageDic.cam} 温漂模型加载成功");

                }

                otherSet.Load();

                //关闭plc通讯
                plcClose();
                if (!plcInit())
                {
                    return;
                }
                ////连接设备
                foreach (var item in 相机.Keys)
                {
                    if (相机[item].OpenByName(item))
                    {
                        ShowMessage(item + $"{Resources.LanguageDic.cam_open_success}");
                    }
                    else
                    {
                        ShowMessage(item + $"{Resources.LanguageDic.cam_open_fail}", Color.Red);
                        return;
                    }
                }
                foreach (var item in robots.Keys)
                {
                    if (robots[item].Open())
                    {
                        ShowMessage(item + $" {Resources.LanguageDic.robot_connect_success}");
                    }
                    else
                    {
                        ShowMessage(item + $" {Resources.LanguageDic.robot_connect_fail}", Color.Red);
                        return;
                    }
                }
                if (!sqlEnable)
                {
                    try
                    {
                        sql = new wSql("127.0.0.1", "admin", "admin", "honda");
                        sql.Open();
                        ShowMessage($"{Resources.LanguageDic.database_connect_success}！");
                        sql.Close();
                        sqlEnable = true;
                    }
                    catch (Exception ex)
                    {
                        ShowMessage($"{Resources.LanguageDic.database_connect_fail}！" + ex.Message, Color.Red);
                        sqlEnable = false;
                    }
                }

                threadSaveImage = new Thread(SaveImage);
                threadSaveImage.Start();

                alive.Enabled = true;
                //DIO dIO_L = new DIO("L");
                //DIO dIO_R = new DIO("R");
                while (!stop)
                {
                    if (loadAgain)//热重载参数
                    {
                        车型参数.Clear();
                        车型参数排序key.Clear();
                        otherSet.Load();
                        loadAgain = false;
                    }

                    bAbort = false;
                    //信号复位
                    ShowMessage("信号开始复位");
                    var resetReadyResult = plc.Write(camIODict["L"]["Readily"].Address, false);
                    if (!resetReadyResult.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.ready_write_fail}，错误码：{resetReadyResult.ErrorCode}，错误信息：{resetReadyResult.Message}", Color.Red);
                    }
                    var resetRunningResult = plc.Write(camIODict["L"]["Running"].Address, false);
                    if (!resetRunningResult.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.running_write_fail}，错误码：{resetRunningResult.ErrorCode}，错误信息：{resetRunningResult.Message}", Color.Red);
                    }
                    var resetCheckFinishResult = plc.Write(camIODict["L"]["Check_Finish"].Address, false);
                    if (!resetCheckFinishResult.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.check_result_readable_write_fail}，错误码：{resetCheckFinishResult.ErrorCode}，错误信息：{resetCheckFinishResult.Message}", Color.Red);
                    }
                    var resetCheckResult = plc.Write(camIODict["L"]["Result"].Address, false);
                    if (!resetCheckResult.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.check_result_write_fail}，错误码：{resetCheckResult.ErrorCode}，错误信息：{resetCheckResult.Message}", Color.Red);
                    }

                    var resetResultOk = plc.Write(camIODict["L"]["ResultOK"].Address, false);
                    if (!resetResultOk.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.check_result_ok_write_fail}，错误码：{resetResultOk.ErrorCode}，错误信息：{resetResultOk.Message}", Color.Red);
                    }

                    var resetResultNg = plc.Write(camIODict["L"]["ResultNG"].Address, false);
                    if (!resetResultNg.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.check_result_ng_write_fail}，错误码：{resetResultNg.ErrorCode}，错误信息：{resetResultNg.Message}", Color.Red);
                    }

                    var resetAcqFinishL = plc.Write(camIODict["L"]["Acq_Finish"].Address, false);
                    if (!resetAcqFinishL.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.L_photo_finish_write_fail}，错误码：{resetAcqFinishL.ErrorCode}，错误信息：{resetAcqFinishL.Message}", Color.Red);
                    }
                    var resetAcqFinishR = plc.Write(camIODict["R"]["Acq_Finish"].Address, false);
                    if (!resetAcqFinishR.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.R_photo_finish_write_fail}，错误码：{resetAcqFinishR.ErrorCode}，错误信息：{resetAcqFinishR.Message}", Color.Red);
                    }


                    //

                    var resetCarModelResult = plc.Write(camIODict["L"]["Feedback_Car_Model"].Address, 0);
                    if (!resetCarModelResult.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.model_no_code_write_fail}，错误码：{resetCarModelResult.ErrorCode}，错误信息：{resetCarModelResult.Message}", Color.Red);
                    }

                    var resetPointNumberL = plc.Write(camIODict["L"]["Feedback_Check_Point_NO"].Address, 0);
                    if (!resetPointNumberL.IsSuccess)
                    {
                        ShowMessage("L" + $"{Resources.LanguageDic.Point_number_writing_failed}，错误码：{resetPointNumberL.ErrorCode}，错误信息：{resetPointNumberL.Message}", Color.Red);
                    }

                    var resetPointNumberR = plc.Write(camIODict["R"]["Feedback_Check_Point_NO"].Address, 0);
                    if (!resetPointNumberR.IsSuccess)
                    {
                        ShowMessage("R" + $"{Resources.LanguageDic.Point_number_writing_failed}，错误码：{resetPointNumberR.ErrorCode}，错误信息：{resetPointNumberR.Message}", Color.Red);
                    }
                    Thread.Sleep(100);
                    var lastStartResult = plc.ReadBool(camIODict["L"]["Start"].Address);
                    if (!lastStartResult.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.start_signal_read_fail}，错误码：{lastStartResult.ErrorCode}，错误信息：{lastStartResult.Message}", Color.Red);
                        return;
                    }
                    ShowMessage("信号复位完成");
                    for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                    {
                        if (stop) return;

                        var readyResult = plc.Write(camIODict["L"]["Readily"].Address, true);
                        if (!readyResult.IsSuccess)
                        {
                            ShowMessage($"{Resources.LanguageDic.ready_write_fail}，错误码：{readyResult.ErrorCode}，错误信息：{readyResult.Message}", Color.Red);
                            return;
                        }

                        Thread.Sleep(10);
                        var checkSignalResult = plc.ReadBool(camIODict["L"]["Readily"].Address);
                        if (!checkSignalResult.IsSuccess)
                        {
                            ShowMessage($"准备信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                            return;
                        }

                        if (checkSignalResult.Content == true)
                        {
                            ShowMessage(Resources.LanguageDic.output_ready_signal);
                            break;
                        }

                        if (attempt == PlcWriteMaxAttempts)
                        {
                            ShowMessage($"准备好信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{true}，最后读回值：{checkSignalResult.Content}", Color.Red);
                            return;
                        }

                        ShowMessage($"准备好信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                        Thread.Sleep(10);
                    }

                    lblSysStatus.BeginInvoke(new Action(() =>
                    {
                        lblSysStatus.Text = Resources.LanguageDic.wait;
                        lblSysStatus.BackColor = Color.Yellow;
                    }));

                    System.Diagnostics.Stopwatch sp = new System.Diagnostics.Stopwatch();
                    ShowMessage(Resources.LanguageDic.wait_start_signal);
                    while (true)
                    {
                        if (stop) return;
                        var val = plc.ReadBool(camIODict["L"]["Start"].Address);
                        if (val.IsSuccess)
                        {
                            if ((val.Content == true && lastStartResult.Content == false) || bSkipStart)
                            {
                                bSkipStart = false;
                                sp.Start();
                                ShowMessage(Resources.LanguageDic.reserve_start_signal);
                                break;
                            }
                            lastStartResult = val;
                        }
                        else
                        {
                            ShowMessage($"{Resources.LanguageDic.start_signal_read_fail}，错误码：{val.ErrorCode}，错误信息：{val.Message}", Color.Red);
                            //return;
                        }
                        Thread.Sleep(50);
                    }

                    ////是否空运行
                    //var dry_mode = plc.ReadBool(camIODict["L"]["空运行"].Address);
                    //if (!dry_mode.IsSuccess)
                    //{
                    //    ShowMessage(Resources.LanguageDic.run_empty_signal_read_fail, Color.Red);
                    //    return;
                    //}
                    //bDry_mode = dry_mode.Content;
                    bDry_mode = false;
                    ShowMessage(Resources.LanguageDic.run_empty_signal + bDry_mode);

                    //读车型连番
                    var carKind = plc.ReadInt16(camIODict["L"]["Car_Model"].Address);
					//if (isCalibStart)
     //               {
     //                   //如果是校准的，都改为校准的车型
     //                   carKind.Content = (ushort)otherSet.olmCarKind;
     //               }
                    
                    if (!carKind.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.model_no_code_read_fail}，错误码：{carKind.ErrorCode}，错误信息：{carKind.Message}", Color.Red);
                        return;
                    }

                    //反馈车型码
                    //读车型连番
                    var writecarKind = plc.Write(camIODict["L"]["Feedback_Car_Model"].Address, carKind.Content);
                    if (!writecarKind.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.model_no_code_write_fail}，错误码：{writecarKind.ErrorCode}，错误信息：{writecarKind.Message}", Color.Red);
                        return;
                    }

                    //转换成整十数，暂时屏蔽，没啥用
                    //carKind.Content[0] = (short)(carKind.Content[0] / 10 * 10);

                    // 暂时不用托盘号和连番号，都写死为1
                    short carNum = 1;

                    short TRnum = 1;

                    //var carNumInfo = ReadInt16(DIO.连番信息, 1);
                    //if (!carNumInfo.IsSuccess)
                    //{
                    //    ShowMessage(Resources.LanguageDic.car_no_info_read_fail, Color.Red);
                    //    return;
                    //}
                    //short carNum = carNumInfo.Content[0];

                    //var TRnumInfo = ReadInt16(DIO.托盘号, 1);
                    //if (!TRnumInfo.IsSuccess)
                    //{
                    //    ShowMessage(Resources.LanguageDic.pallet_no_read_fail, Color.Red);
                    //    return;
                    //}
                    //short TRnum = TRnumInfo.Content[0];


                    var carNumStringInfo = plc.ReadString(camIODict["L"]["Car_NO"].Address, 10);
                    if (!carNumStringInfo.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.vin_read_fail}，错误码：{carNumStringInfo.ErrorCode}，错误信息：{carNumStringInfo.Message}", Color.Red);
                        return;
                    }

                    // 去除末尾补齐的空字符，保留车架号中有效的数字 0。
                    string carNumString = carNumStringInfo.Content.TrimEnd('\0');

                    ShowMessage(Resources.LanguageDic.model_no2 + carKind.Content);
                    ShowMessage(Resources.LanguageDic.pallet_no + TRnum);
                    ShowMessage(Resources.LanguageDic.car_no2 + carNum);
                    ShowMessage(Resources.LanguageDic.vin2 + carNumString);
                    dateTimeNow = DateTime.Now;

                    string carVIN = carNumString;
                    var chars = Path.GetInvalidFileNameChars();
                    string path = $"{otherSet.imagePath}\\{carKind.Content}\\{TRnum}\\{dateTimeNow:yyyy-MM-dd HH_mm_ss} {carVIN}";
                    foreach (char c in chars)
                    {
                        if (carNumString.Contains(c))
                        {
                            ShowMessage($"{Resources.LanguageDic.vin2}{Resources.LanguageDic.contains_illegal_characters}" + c, Color.Yellow);
                            //carVIN = "";
                            path = $"{otherSet.imagePath}\\{carKind.Content}\\{TRnum}\\{dateTimeNow:yyyy-MM-dd HH_mm_ss}";

                            //临时屏蔽
                            //break;
                        }
                    }


                    //if (!bDry_mode)
                    //{
                    //    //try
                    //    //{
                    //    Directory.CreateDirectory(path);
                    //    //}
                    //    //catch (Exception ex)
                    //    //{
                    //    //    ShowMessage(ex.ToString(), Color.Red);
                    //    //    path = $"{otherSet.imagePath}\\{carKind.Content[0]}\\{TRnum.Content[0]}\\{dateTimeNow:yyyy-MM-dd HH_mm_ss}";
                    //    //    Directory.CreateDirectory(path);
                    //    //}
                    //}

                    int pointNumMaxL = 0;//最大点位号
                    int pointNumMaxR = 0;//最大点位号

                    if (!车型参数.ContainsKey($"{carKind.Content}-{TRnum}"))
                    {
                        string[] carPaths = Directory.GetDirectories("Data\\Car", $"{carKind.Content}-{TRnum}-*");
                        if (carPaths.Length > 0)
                        {
                            string dirName = Path.GetFileNameWithoutExtension(carPaths[0]);
                            string[] strings = dirName.Split('-');
                            if (strings.Length == 3 && int.TryParse(strings[0], out int 车型号) && int.TryParse(strings[1], out int 托盘号))
                            {
                                if (!车型号转名称.ContainsKey(车型号))
                                {
                                    车型号转名称.Add(车型号, strings[2]);
                                }
                                if (!车型参数.ContainsKey($"{车型号}-{托盘号}"))
                                {
                                    Car car = new Car(dirName);
                                    if (car.Load())
                                    {
                                        if (车型参数.Count >= 8)
                                        {
                                            车型参数.Remove(车型参数排序key[0]);
                                            车型参数排序key.Remove(车型参数排序key[0]);
                                        }

                                        //统计检测点数
                                        foreach (var item in car.car)
                                        {
                                            if (item.Key.StartsWith("L"))
                                            {
                                                pointNumMaxL = item.Value.gSets.Count;
                                            }
                                            else if (item.Key.StartsWith("R"))
                                            {
                                                pointNumMaxR = item.Value.gSets.Count;
                                            }
                                        }

                                        车型参数.Add($"{车型号}-{托盘号}", car);
                                        车型参数排序key.Add($"{车型号}-{托盘号}");
                                        ShowMessage($"{dirName}{Resources.LanguageDic.para_load_success}");
                                    }
                                    else
                                    {

                                        ShowMessage($"{dirName}{Resources.LanguageDic.para_load_fail}", Color.Red);
                                    }
                                }
                                else
                                {
                                    Car car = 车型参数[$"{车型号}-{托盘号}"];
                                    //统计检测点数
                                    foreach (var item in car.car)
                                    {
                                        if (item.Key.StartsWith("L"))
                                        {
                                            pointNumMaxL = item.Value.gSets.Count;
                                        }
                                        else if (item.Key.StartsWith("R"))
                                        {
                                            pointNumMaxR = item.Value.gSets.Count;
                                        }
                                    }

                                    ShowMessage($"{dirName}{Resources.LanguageDic.para_already_load}");
                                }
                            }
                        }
                    }
                    else
                    {
                        if (车型号转名称.ContainsKey(carKind.Content))
                        {
                            ShowMessage($"{carKind.Content}-{TRnum}-{车型号转名称[carKind.Content]}{Resources.LanguageDic.para_already_load}");
                        }
                        else
                        {
                            ShowMessage($"{carKind.Content}-{TRnum}{Resources.LanguageDic.para_already_load}");
                        }
                    }

                    string carName = carKind.Content.ToString();
                    if (车型号转名称.ContainsKey(carKind.Content))
                    {
                        carName = 车型号转名称[carKind.Content];
                    }


                    //显示
                    formShow?.UpDataCamImage(null, "Clear");///////////////////////////
                    formShow?.UpDataCarInform(carName, carNumString, pointNumMaxL, pointNumMaxR);/////////////////////////
                    lblSysStatus.BeginInvoke(new Action(() =>
                    {
                        lblSysStatus.Text = Resources.LanguageDic.Running;
                        lblSysStatus.BackColor = Color.Green;
                        labelResult.Text = "--";
                        labelResult.BackColor = Color.Transparent;

                        labelCarKind.Text = carKind.Content.ToString();
                        if (车型号转名称.ContainsKey(carKind.Content))
                        {
                            labelCarName.Text = 车型号转名称[carKind.Content];
                        }
                        else
                        {
                            labelCarName.Text = Resources.LanguageDic.not_exist;
                        }
                        labelCarNum.Text = carNumString;

                        dataGridViewShow.Rows.Clear();
                    }));


                    //信号复位
                    //if (!plc.Write(camIODict["L"]["Check_Finish"].Address, false).IsSuccess)
                    //{
                    //    ShowMessage(Resources.LanguageDic.check_result_readable_write_fail, Color.Red);
                    //}
                    for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                    {
                        if (stop) return;

                        var runningResult = plc.Write(camIODict["L"]["Running"].Address, true);
                        if (!runningResult.IsSuccess)
                        {
                            ShowMessage($"{Resources.LanguageDic.running_write_fail}，错误码：{runningResult.ErrorCode}，错误信息：{runningResult.Message}", Color.Red);
                            return;
                        }

                        Thread.Sleep(10);
                        var checkSignalResult = plc.ReadBool(camIODict["L"]["Running"].Address);
                        if (!checkSignalResult.IsSuccess)
                        {
                            ShowMessage($"运行信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                            return;
                        }

                        if (checkSignalResult.Content == true)
                        {
                            ShowMessage("输出运行中信号true");
                            break;
                        }

                        if (attempt == PlcWriteMaxAttempts)
                        {
                            ShowMessage($"运行中信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{true}，最后读回值：{checkSignalResult.Content}", Color.Red);
                            return;
                        }

                        ShowMessage($"运行中信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                        Thread.Sleep(10);
                    }
                    Thread.Sleep(50);
                    for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                    {
                        if (stop) return;

                        var clearReadyResult = plc.Write(camIODict["L"]["Readily"].Address, false);
                        if (!clearReadyResult.IsSuccess)
                        {
                            ShowMessage($"{Resources.LanguageDic.ready_write_fail}，错误码：{clearReadyResult.ErrorCode}，错误信息：{clearReadyResult.Message}", Color.Red);
                            return;
                        }

                        Thread.Sleep(10);
                        var checkSignalResult = plc.ReadBool(camIODict["L"]["Readily"].Address);
                        if (!checkSignalResult.IsSuccess)
                        {
                            ShowMessage($"准备好信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                            return;
                        }

                        if (checkSignalResult.Content == false)
                        {
                            ShowMessage($"输出准备好信号{false}");
                            break;
                        }

                        if (attempt == PlcWriteMaxAttempts)
                        {
                            ShowMessage($"准备好信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{false}，最后读回值：{checkSignalResult.Content}", Color.Red);
                            return;
                        }

                        ShowMessage($"准备好信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                        Thread.Sleep(10);
                    }
                    // 输出点结果信号,初始化
                    {
                        string IOName = "L";
                        var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];

                        foreach (var item in carSetting.gSets.Keys)
                        {
                            var point3d = new Point3D(0, 0, 0);

                            double dx = 0;
                            double dy = 0;
                            double dz = 0;


                            string address = (int.Parse(camIODict[IOName]["X"].Address.Substring(1, camIODict[IOName]["X"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeXRef = plc.Write("D" + address, (int)(point3d.X * 100));
                            address = (int.Parse(camIODict[IOName]["Y"].Address.Substring(1, camIODict[IOName]["Y"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeYRef = plc.Write("D" + address, (int)(point3d.Y * 100));
                            address = (int.Parse(camIODict[IOName]["Z"].Address.Substring(1, camIODict[IOName]["Z"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeZRef = plc.Write("D" + address, (int)(point3d.Z * 100));
                            address = (int.Parse(camIODict[IOName]["Dx"].Address.Substring(1, camIODict[IOName]["Dx"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeDXRef = plc.Write("D" + address, (int)(dx * 100));
                            address = (int.Parse(camIODict[IOName]["Dy"].Address.Substring(1, camIODict[IOName]["Dy"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeDYRef = plc.Write("D" + address, (int)(dy * 100));
                            address = (int.Parse(camIODict[IOName]["Dz"].Address.Substring(1, camIODict[IOName]["Dz"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeDZRef = plc.Write("D" + address, (int)(dz * 100));
                        }
                        IOName = "R";
                        carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];

                        foreach (var item in carSetting.gSets.Keys)
                        {
                            var point3d = new Point3D(0, 0, 0);

                            double dx = 0;
                            double dy = 0;
                            double dz = 0;

                            string address = (int.Parse(camIODict[IOName]["X"].Address.Substring(1, camIODict[IOName]["X"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeXRef = plc.Write("D" + address, (int)(point3d.X * 100));
                            address = (int.Parse(camIODict[IOName]["Y"].Address.Substring(1, camIODict[IOName]["Y"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeYRef = plc.Write("D" + address, (int)(point3d.Y * 100));
                            address = (int.Parse(camIODict[IOName]["Z"].Address.Substring(1, camIODict[IOName]["Z"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeZRef = plc.Write("D" + address, (int)(point3d.Z * 100));
                            address = (int.Parse(camIODict[IOName]["Dx"].Address.Substring(1, camIODict[IOName]["Dx"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeDXRef = plc.Write("D" + address, (int)(dx * 100));
                            address = (int.Parse(camIODict[IOName]["Dy"].Address.Substring(1, camIODict[IOName]["Dy"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeDYRef = plc.Write("D" + address, (int)(dy * 100));
                            address = (int.Parse(camIODict[IOName]["Dz"].Address.Substring(1, camIODict[IOName]["Dz"].Address.Length - 1)) + (item - 1) * 12).ToString();
                            var writeDZRef = plc.Write("D" + address, (int)(dz * 100));
                        }
                    }


                    //机器人交互
                    bool 检测异常L = true; bool 数据超差L = true;
                    Dictionary<int, Point3D> point3dL = new Dictionary<int, Point3D>();
                    Dictionary<int, Point3D> point3dBaseL = new Dictionary<int, Point3D>();
                    Dictionary<int, Dictionary<string, string>> sqlValuePairsL = new Dictionary<int, Dictionary<string, string>>();
                    taskL = Task.Run(new Action(() =>
                    {
                        string key = "L";
                        //判断是做温漂还是检测
                        if (carKind.Content == otherSet.olmCarKind)
                        {
                            if (相机参数.ContainsKey(key) && 车型参数.ContainsKey($"{carKind.Content}-{TRnum}") && 车型参数[$"{carKind.Content}-{TRnum}"].car.ContainsKey(key))
                            {
                                RobotRunTempareCalib(path, 相机[key], robots[key], 相机参数[key], 车型参数[$"{carKind.Content}-{TRnum}"].car[key], key, camIODict[key]);
                            }
                            else
                            {
                                ShowMessage(Resources.LanguageDic.no_cam_calib, Color.Red);
                                return;
                            }
                        }
                        else
                        {
                            if (相机参数.ContainsKey(key) && 车型参数.ContainsKey($"{carKind.Content}-{TRnum}") && 车型参数[$"{carKind.Content}-{TRnum}"].car.ContainsKey(key))
                            {
                                RobotRun(path, 相机[key], robots[key], 相机参数[key], 车型参数[$"{carKind.Content}-{TRnum}"].car[key], TempareCalib[key], key, camIODict[key], out point3dL, out point3dBaseL, out sqlValuePairsL, ref 检测异常L, ref 数据超差L);
                            }
                            else
                            {
                                RobotRun(path, 相机[key], robots[key], null, null, null, key, camIODict[key], out point3dL, out point3dBaseL, out sqlValuePairsL, ref 检测异常L, ref 数据超差L);
                            }
                        }

                    }));
                    bool 检测异常R = true; bool 数据超差R = true;
                    Dictionary<int, Point3D> point3dR = new Dictionary<int, Point3D>();
                    Dictionary<int, Point3D> point3dBaseR = new Dictionary<int, Point3D>();
                    Dictionary<int, Dictionary<string, string>> sqlValuePairsR = new Dictionary<int, Dictionary<string, string>>();
                    taskR = Task.Run(new Action(() =>
                    {
                        string key = "R";

                        if (carKind.Content == otherSet.olmCarKind)
                        {
                            if (相机参数.ContainsKey(key) && 车型参数.ContainsKey($"{carKind.Content}-{TRnum}") && 车型参数[$"{carKind.Content}-{TRnum}"].car.ContainsKey(key))
                            {
                                RobotRunTempareCalib(path, 相机[key], robots[key], 相机参数[key], 车型参数[$"{carKind.Content}-{TRnum}"].car[key], key, camIODict[key]);
                            }
                            else
                            {
                                ShowMessage(Resources.LanguageDic.no_cam_calib, Color.Red);
                                return;
                            }
                        }
                        else
                        {
                            if (相机参数.ContainsKey(key) && 车型参数.ContainsKey($"{carKind.Content}-{TRnum}") && 车型参数[$"{carKind.Content}-{TRnum}"].car.ContainsKey(key))
                            {
                                RobotRun(path, 相机[key], robots[key], 相机参数[key], 车型参数[$"{carKind.Content}-{TRnum}"].car[key], TempareCalib[key], key, camIODict[key], out point3dR, out point3dBaseR, out sqlValuePairsR, ref 检测异常R, ref 数据超差R);
                            }
                            else
                            {
                                RobotRun(path, 相机[key], robots[key], null, null, null, key, camIODict[key], out point3dR, out point3dBaseR, out sqlValuePairsR, ref 检测异常R, ref 数据超差R);
                            }
                        }

                    }));



                    //等待机器人任务完成，先屏蔽右边
                    ShowMessage(Resources.LanguageDic.wait_for_robot_finish);
                    while (!(taskL.IsCompleted && taskR.IsCompleted))
                    {
                        if (stop) return;

                        if (robotStop) return;

                        Thread.Sleep(10);
                    }
                    // 两侧任务可能在同一次轮询间隔内退出，需要在汇总结果前再次确认停止状态。
                    if (stop || robotStop) return;

                    //while (!(taskR.IsCompleted))
                    //{
                    //    if (stop) return;

                    //    Thread.Sleep(10);
                    //}


                    if (bAbort)
                    {
                        continue;
                    }

                    if (taskR.IsFaulted)
                    {
                        string msg = "";
                        msg = taskR.Exception?.ToString();
                        ShowMessage($"{Resources.LanguageDic.R_robot_error}：" + msg, Color.Red);
                        检测异常R = false;
                    }
                    else if (taskR.IsCanceled)
                    {
                        ShowMessage($"{Resources.LanguageDic.R_robot_cancle}");
                    }
                    else
                    {
                        ShowMessage($"{Resources.LanguageDic.R_robot_finish}");
                    }

                    if (carKind.Content != otherSet.olmCarKind)
                    {
                        //检测的重新计算
                        try
                        {
                            Dictionary<int, Point3D> point3dLNew = new Dictionary<int, Point3D>();
                            Dictionary<int, Point3D> point3dRNew = new Dictionary<int, Point3D>();

                            ShowMessage($"3D结果微调计算开始...");

                            if (point3dBaseL.Count() + point3dBaseR.Count() >= 3)
                            {
                                HTuple px = new HTuple();
                                HTuple py = new HTuple();
                                HTuple pz = new HTuple();
                                HTuple qx = new HTuple();
                                HTuple qy = new HTuple();
                                HTuple qz = new HTuple();
                                foreach (var item in point3dBaseL.Keys)
                                {
                                    if (point3dL.ContainsKey(item))
                                    {
                                        px.Append(point3dL[item].X);
                                        py.Append(point3dL[item].Y);
                                        pz.Append(point3dL[item].Z);
                                        qx.Append(point3dBaseL[item].X);
                                        qy.Append(point3dBaseL[item].Y);
                                        qz.Append(point3dBaseL[item].Z);
                                    }
                                    else
                                    {
                                        ShowMessage($"{Resources.LanguageDic.exist}point3dBaseL[{item}]{Resources.LanguageDic.but_not_exist}point3dL[{item}", Color.Red);
                                    }
                                }
                                foreach (var item in point3dBaseR.Keys)
                                {
                                    if (point3dR.ContainsKey(item))
                                    {
                                        px.Append(point3dR[item].X);
                                        py.Append(point3dR[item].Y);
                                        pz.Append(point3dR[item].Z);
                                        qx.Append(point3dBaseR[item].X);
                                        qy.Append(point3dBaseR[item].Y);
                                        qz.Append(point3dBaseR[item].Z);
                                    }
                                    else
                                    {
                                        ShowMessage($"{Resources.LanguageDic.exist}point3dBaseR[{item}]{Resources.LanguageDic.but_not_exist}point3dR[{item}", Color.Red);
                                    }
                                }

                                ShowMessage($"3D结果微调计算结束");

                                ShowMessage($"3D结果显示");

                                if (qz.Length >= 3)
                                {
                                    HHomMat3D hHomMat3D = new HHomMat3D();
                                    hHomMat3D.VectorToHomMat3d("rigid", px, py, pz, qx, qy, qz);

                                    数据超差L = true;
                                    foreach (var item in point3dL.Keys)
                                    {
                                        double nx = hHomMat3D.AffineTransPoint3d(point3dL[item].X, point3dL[item].Y, point3dL[item].Z, out double ny, out double nz);
                                        point3dLNew.Add(item, new Point3D(nx, ny, nz));

                                        //重新计算
                                        string IOName = "L";
                                        var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];
                                        double dx = nx - carSetting.gSets[item].X;
                                        double dy = ny - carSetting.gSets[item].Y;
                                        double dz = nz - carSetting.gSets[item].Z;
                                        double dd = Math.Sqrt(dx * dx + dy * dy + dz * dz);

                                        var 测点数据表 = sqlValuePairsL[item];
                                        测点数据表["X"] = nx.ToString("0.000");
                                        测点数据表["Y"] = ny.ToString("0.000");
                                        测点数据表["Z"] = nz.ToString("0.000");
                                        测点数据表["DX"] = dx.ToString("0.000");
                                        测点数据表["DY"] = dy.ToString("0.000");
                                        测点数据表["DZ"] = dz.ToString("0.000");
                                        测点数据表["DD"] = dd.ToString("0.000");

                                        //重新显示
                                        dataGridViewShow.BeginInvoke(new Action(() =>
                                        {
                                            int index = dataGridViewShow.Rows.Add("*" + IOName + item, nx.ToString("0.000"), ny.ToString("0.000"), nz.ToString("0.000"), dx.ToString("0.000"), dy.ToString("0.000"), dz.ToString("0.000"), dd.ToString("0.000"));
                                            if (dx < carSetting.gSets[item].minDX || dx > carSetting.gSets[item].maxDX)
                                            {
                                                dataGridViewShow.Rows[index].Cells[4].Style.BackColor = Color.Red;
                                            }
                                            if (dy < carSetting.gSets[item].minDY || dy > carSetting.gSets[item].maxDY)
                                            {
                                                dataGridViewShow.Rows[index].Cells[5].Style.BackColor = Color.Red;
                                            }
                                            if (dz < carSetting.gSets[item].minDZ || dz > carSetting.gSets[item].maxDZ)
                                            {
                                                dataGridViewShow.Rows[index].Cells[6].Style.BackColor = Color.Red;
                                            }
                                        }));
                                        if (dx < carSetting.gSets[item].minDX || dx > carSetting.gSets[item].maxDX)
                                        {
                                            数据超差L = false;
                                        }
                                        if (dy < carSetting.gSets[item].minDY || dy > carSetting.gSets[item].maxDY)
                                        {
                                            数据超差L = false;
                                        }
                                        if (dz < carSetting.gSets[item].minDZ || dz > carSetting.gSets[item].maxDZ)
                                        {
                                            数据超差L = false;
                                        }
                                        formShow?.UpDataXYZ(new Point3D(nx, ny, nz), IOName + item);////////////////////////
                                    }
                                    数据超差R = true;

                                    foreach (var item in point3dR.Keys)
                                    {
                                        double nx = hHomMat3D.AffineTransPoint3d(point3dR[item].X, point3dR[item].Y, point3dR[item].Z, out double ny, out double nz);
                                        point3dRNew.Add(item, new Point3D(nx, ny, nz));

                                        //重新计算
                                        string IOName = "R";
                                        var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];
                                        double dx = nx - carSetting.gSets[item].X;
                                        double dy = ny - carSetting.gSets[item].Y;
                                        double dz = nz - carSetting.gSets[item].Z;
                                        double dd = Math.Sqrt(dx * dx + dy * dy + dz * dz);

                                        var 测点数据表 = sqlValuePairsR[item];
                                        测点数据表["X"] = nx.ToString("0.000");
                                        测点数据表["Y"] = ny.ToString("0.000");
                                        测点数据表["Z"] = nz.ToString("0.000");
                                        测点数据表["DX"] = dx.ToString("0.000");
                                        测点数据表["DY"] = dy.ToString("0.000");
                                        测点数据表["DZ"] = dz.ToString("0.000");
                                        测点数据表["DD"] = dd.ToString("0.000");

                                        //重新显示
                                        dataGridViewShow.BeginInvoke(new Action(() =>
                                        {
                                            int index = dataGridViewShow.Rows.Add("*" + IOName + item, nx.ToString("0.000"), ny.ToString("0.000"), nz.ToString("0.000"), dx.ToString("0.000"), dy.ToString("0.000"), dz.ToString("0.000"), dd.ToString("0.000"));
                                            if (dx < carSetting.gSets[item].minDX || dx > carSetting.gSets[item].maxDX)
                                            {
                                                dataGridViewShow.Rows[index].Cells[4].Style.BackColor = Color.Red;
                                            }
                                            if (dy < carSetting.gSets[item].minDY || dy > carSetting.gSets[item].maxDY)
                                            {
                                                dataGridViewShow.Rows[index].Cells[5].Style.BackColor = Color.Red;
                                            }
                                            if (dz < carSetting.gSets[item].minDZ || dz > carSetting.gSets[item].maxDZ)
                                            {
                                                dataGridViewShow.Rows[index].Cells[6].Style.BackColor = Color.Red;
                                            }
                                        }));
                                        if (dx < carSetting.gSets[item].minDX || dx > carSetting.gSets[item].maxDX)
                                        {
                                            数据超差R = false;
                                        }
                                        if (dy < carSetting.gSets[item].minDY || dy > carSetting.gSets[item].maxDY)
                                        {
                                            数据超差R = false;
                                        }
                                        if (dz < carSetting.gSets[item].minDZ || dz > carSetting.gSets[item].maxDZ)
                                        {
                                            数据超差R = false;
                                        }
                                        formShow?.UpDataXYZ(new Point3D(nx, ny, nz), IOName + item);////////////////////////
                                    }
                                }
                                else
                                {
                                    ShowMessage($"{Resources.LanguageDic.The_number_of_coordinate_points_is_less_than}3，{Resources.LanguageDic.Unable_to_reconstruct_coordinates}", Color.Red);
                                }

                                ShowMessage($"3D结果显示完成");

                            }

                            // 判断结果数量与检测数量是否一致
                            {
                                string IOName = "L";
                                var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];
                                if (carSetting.gSets.Keys.Count != point3dL.Count)
                                {
                                    数据超差L = false;
                                }

                            }
                            {
                                string IOName = "R";
                                var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];
                                if (carSetting.gSets.Keys.Count != point3dR.Count)
                                {
                                    数据超差R = false;
                                }

                            }

                            ShowMessage($"3D结果输出复位");

                            // 输出前，先复位一下
                            // 输出点结果信号,初始化
                            {
                                string IOName = "L";
                                var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];

                                foreach (var item in carSetting.gSets.Keys)
                                {
                                    var point3d = new Point3D(0, 0, 0);

                                    double dx = 0;
                                    double dy = 0;
                                    double dz = 0;


                                    string address = (int.Parse(camIODict[IOName]["X"].Address.Substring(1, camIODict[IOName]["X"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeXRef = plc.Write("D" + address, (int)(point3d.X * 100));
                                    address = (int.Parse(camIODict[IOName]["Y"].Address.Substring(1, camIODict[IOName]["Y"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeYRef = plc.Write("D" + address, (int)(point3d.Y * 100));
                                    address = (int.Parse(camIODict[IOName]["Z"].Address.Substring(1, camIODict[IOName]["Z"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeZRef = plc.Write("D" + address, (int)(point3d.Z * 100));
                                    address = (int.Parse(camIODict[IOName]["Dx"].Address.Substring(1, camIODict[IOName]["Dx"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDXRef = plc.Write("D" + address, (int)(dx * 100));
                                    address = (int.Parse(camIODict[IOName]["Dy"].Address.Substring(1, camIODict[IOName]["Dy"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDYRef = plc.Write("D" + address, (int)(dy * 100));
                                    address = (int.Parse(camIODict[IOName]["Dz"].Address.Substring(1, camIODict[IOName]["Dz"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDZRef = plc.Write("D" + address, (int)(dz * 100));
                                }
                                IOName = "R";
                                carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];

                                foreach (var item in carSetting.gSets.Keys)
                                {
                                    var point3d = new Point3D(0, 0, 0);

                                    double dx = 0;
                                    double dy = 0;
                                    double dz = 0;

                                    string address = (int.Parse(camIODict[IOName]["X"].Address.Substring(1, camIODict[IOName]["X"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeXRef = plc.Write("D" + address, (int)(point3d.X * 100));
                                    address = (int.Parse(camIODict[IOName]["Y"].Address.Substring(1, camIODict[IOName]["Y"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeYRef = plc.Write("D" + address, (int)(point3d.Y * 100));
                                    address = (int.Parse(camIODict[IOName]["Z"].Address.Substring(1, camIODict[IOName]["Z"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeZRef = plc.Write("D" + address, (int)(point3d.Z * 100));
                                    address = (int.Parse(camIODict[IOName]["Dx"].Address.Substring(1, camIODict[IOName]["Dx"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDXRef = plc.Write("D" + address, (int)(dx * 100));
                                    address = (int.Parse(camIODict[IOName]["Dy"].Address.Substring(1, camIODict[IOName]["Dy"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDYRef = plc.Write("D" + address, (int)(dy * 100));
                                    address = (int.Parse(camIODict[IOName]["Dz"].Address.Substring(1, camIODict[IOName]["Dz"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDZRef = plc.Write("D" + address, (int)(dz * 100));
                                }
                            }
                            // 延时，不知道是否真的能把结果先复位
                            Thread.Sleep(100);

                            ShowMessage($"3D结果输出开始");

                            // 输出点结果信号
                            if (point3dBaseL.Count() + point3dBaseR.Count() >= 3)
                            {
                                foreach (var item in point3dLNew.Keys)
                                {
                                    string IOName = "L";
                                    var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];
                                    var point3d = point3dLNew[item];

                                    double dx = point3d.X - carSetting.gSets[item].X;
                                    double dy = point3d.Y - carSetting.gSets[item].Y;
                                    double dz = point3d.Z - carSetting.gSets[item].Z;


                                    string address = (int.Parse(camIODict[IOName]["X"].Address.Substring(1, camIODict[IOName]["X"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeXRef = plc.Write("D" + address, (int)(point3d.X * 100));
                                    address = (int.Parse(camIODict[IOName]["Y"].Address.Substring(1, camIODict[IOName]["Y"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeYRef = plc.Write("D" + address, (int)(point3d.Y * 100));
                                    address = (int.Parse(camIODict[IOName]["Z"].Address.Substring(1, camIODict[IOName]["Z"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeZRef = plc.Write("D" + address, (int)(point3d.Z * 100));
                                    address = (int.Parse(camIODict[IOName]["Dx"].Address.Substring(1, camIODict[IOName]["Dx"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDXRef = plc.Write("D" + address, (int)(dx * 100));
                                    address = (int.Parse(camIODict[IOName]["Dy"].Address.Substring(1, camIODict[IOName]["Dy"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDYRef = plc.Write("D" + address, (int)(dy * 100));
                                    address = (int.Parse(camIODict[IOName]["Dz"].Address.Substring(1, camIODict[IOName]["Dz"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDZRef = plc.Write("D" + address, (int)(dz * 100));

                                }
                                foreach (var item in point3dRNew.Keys)
                                {
                                    string IOName = "R";
                                    var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];
                                    var point3d = point3dRNew[item];

                                    double dx = point3d.X - carSetting.gSets[item].X;
                                    double dy = point3d.Y - carSetting.gSets[item].Y;
                                    double dz = point3d.Z - carSetting.gSets[item].Z;


                                    string address = (int.Parse(camIODict[IOName]["X"].Address.Substring(1, camIODict[IOName]["X"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeXRef = plc.Write("D" + address, (int)(point3d.X * 100));
                                    address = (int.Parse(camIODict[IOName]["Y"].Address.Substring(1, camIODict[IOName]["Y"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeYRef = plc.Write("D" + address, (int)(point3d.Y * 100));
                                    address = (int.Parse(camIODict[IOName]["Z"].Address.Substring(1, camIODict[IOName]["Z"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeZRef = plc.Write("D" + address, (int)(point3d.Z * 100));
                                    address = (int.Parse(camIODict[IOName]["Dx"].Address.Substring(1, camIODict[IOName]["Dx"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDXRef = plc.Write("D" + address, (int)(dx * 100));
                                    address = (int.Parse(camIODict[IOName]["Dy"].Address.Substring(1, camIODict[IOName]["Dy"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDYRef = plc.Write("D" + address, (int)(dy * 100));
                                    address = (int.Parse(camIODict[IOName]["Dz"].Address.Substring(1, camIODict[IOName]["Dz"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDZRef = plc.Write("D" + address, (int)(dz * 100));
                                }
                            }
                            else
                            {
                                foreach (var item in point3dL.Keys)
                                {
                                    string IOName = "L";
                                    var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];
                                    var point3d = point3dL[item];

                                    double dx = point3d.X - carSetting.gSets[item].X;
                                    double dy = point3d.Y - carSetting.gSets[item].Y;
                                    double dz = point3d.Z - carSetting.gSets[item].Z;


                                    string address = (int.Parse(camIODict[IOName]["X"].Address.Substring(1, camIODict[IOName]["X"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeXRef = plc.Write("D" + address, (int)(point3d.X * 100));
                                    address = (int.Parse(camIODict[IOName]["Y"].Address.Substring(1, camIODict[IOName]["Y"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeYRef = plc.Write("D" + address, (int)(point3d.Y * 100));
                                    address = (int.Parse(camIODict[IOName]["Z"].Address.Substring(1, camIODict[IOName]["Z"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeZRef = plc.Write("D" + address, (int)(point3d.Z * 100));
                                    address = (int.Parse(camIODict[IOName]["Dx"].Address.Substring(1, camIODict[IOName]["Dx"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDXRef = plc.Write("D" + address, (int)(dx * 100));
                                    address = (int.Parse(camIODict[IOName]["Dy"].Address.Substring(1, camIODict[IOName]["Dy"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDYRef = plc.Write("D" + address, (int)(dy * 100));
                                    address = (int.Parse(camIODict[IOName]["Dz"].Address.Substring(1, camIODict[IOName]["Dz"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDZRef = plc.Write("D" + address, (int)(dz * 100));
                                }
                                foreach (var item in point3dR.Keys)
                                {
                                    string IOName = "R";
                                    var carSetting = 车型参数[$"{carKind.Content}-{TRnum}"].car[IOName];
                                    var point3d = point3dR[item];

                                    double dx = point3d.X - carSetting.gSets[item].X;
                                    double dy = point3d.Y - carSetting.gSets[item].Y;
                                    double dz = point3d.Z - carSetting.gSets[item].Z;


                                    string address = (int.Parse(camIODict[IOName]["X"].Address.Substring(1, camIODict[IOName]["X"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeXRef = plc.Write("D" + address, (int)(point3d.X * 100));
                                    address = (int.Parse(camIODict[IOName]["Y"].Address.Substring(1, camIODict[IOName]["Y"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeYRef = plc.Write("D" + address, (int)(point3d.Y * 100));
                                    address = (int.Parse(camIODict[IOName]["Z"].Address.Substring(1, camIODict[IOName]["Z"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeZRef = plc.Write("D" + address, (int)(point3d.Z * 100));
                                    address = (int.Parse(camIODict[IOName]["Dx"].Address.Substring(1, camIODict[IOName]["Dx"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDXRef = plc.Write("D" + address, (int)(dx * 100));
                                    address = (int.Parse(camIODict[IOName]["Dy"].Address.Substring(1, camIODict[IOName]["Dy"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDYRef = plc.Write("D" + address, (int)(dy * 100));
                                    address = (int.Parse(camIODict[IOName]["Dz"].Address.Substring(1, camIODict[IOName]["Dz"].Address.Length - 1)) + (item - 1) * 12).ToString();
                                    var writeDZRef = plc.Write("D" + address, (int)(dz * 100));
                                }
                            }

                            ShowMessage($"3D结果输出完成");

                        }
                        catch (Exception ex)
                        {
                            ShowMessage($"{Resources.LanguageDic.reconstruct_coordinates_error}：" + ex.ToString(), Color.Red);
                        }

                        ShowMessage($"开始保存数据到数据库");

                        if (!bDry_mode)
                        {
                            try
                            {
                                if (sqlEnable)
                                {
                                    sql?.Open();
                                    sql?.BeginTransaction();
                                    try
                                    {
                                        Dictionary<string, string> 车辆信息表 = new Dictionary<string, string>
                                    {
                                        { "时间", dateTimeNow.ToString("yyyy-MM-dd HH:mm:ss") },
                                        { "车型", carKind.Content.ToString() },
                                        { "连番", carNum.ToString() },
                                        { "托盘号", TRnum.ToString() },
                                        { "车架号", carNumString }
                                    };
                                        int r = sql.InsertRow(sql.Database + ".车辆信息表", 车辆信息表);

                                        foreach (var item in sqlValuePairsL.Keys)
                                        {
                                            sql.InsertRow(sql.Database + ".测点数据表", sqlValuePairsL[item]);
                                        }
                                        foreach (var item in sqlValuePairsR.Keys)
                                        {
                                            sql.InsertRow(sql.Database + ".测点数据表", sqlValuePairsR[item]);
                                        }

                                        sql.Commit();
                                    }
                                    catch (Exception ex)
                                    {
                                        sql.Rollback();
                                        ShowMessage(ex.ToString(), Color.Red);
                                    }
                                    sql?.Close();
                                }
                            }
                            catch (Exception ex)
                            {
                                ShowMessage($"{Resources.LanguageDic.database_write_error}：{ex}", Color.Red);
                            }
                        }
                        ShowMessage($"数据保存完成");

                    }
                    else
                    {
                        //执行标定
                        foreach (var camName in TempareCalib.Keys)
                        {
                            var oLM = TempareCalib[camName];
                            string dir1 = $"./Data/TempareCalib/{camName}/dir1";

                            string dir2 = $"./Data/TempareCalib/{camName}/dir2";
                            string camXYZMapPath, lightXYZMapPath, lightInCamPath, toolInCamPath;
                            camXYZMapPath = $"./Data/Cam/{camName}/camImage.tiff";
                            lightXYZMapPath = $"./Data/Cam/{camName}/lightImage.tiff";


                            lightInCamPath = $"./Data/Cam/{camName}/LightInCam.dat";
                            toolInCamPath = $"./Data/Cam/{camName}/ToolInCam.dat";


                            bool rt = oLM.calib(dir1, dir2, camXYZMapPath, lightXYZMapPath, lightInCamPath, toolInCamPath);
                            if (!rt)
                            {
                                ShowMessage($"{Resources.LanguageDic.robot_tempareture_calib_fail}");
                                数据超差L = false;
                                数据超差R = false;
                            }
                            else
                            {
                                ShowMessage($"{Resources.LanguageDic.robot_tempareture_calib_success}");
                                ShowMessage($"calib precision {oLM.errMsg}");
                            }
                        }
                    }

                    //处理结果
                    bool bResult = 数据超差L && 数据超差R;

                    ShowMessage($"{Resources.LanguageDic.check_result}" + bResult);

                    if (checkBox_KeepOK.Checked)
                    {
                        bResult = true;
                    }


                    //输出信号
                    for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                    {
                        if (stop) return;

                        var checkResult = plc.Write(camIODict["L"]["Result"].Address, bResult);
                        if (!checkResult.IsSuccess)
                        {
                            ShowMessage($"{Resources.LanguageDic.check_result_write_fail}，错误码：{checkResult.ErrorCode}，错误信息：{checkResult.Message}", Color.Red);
                            return;
                        }

                        Thread.Sleep(10);
                        var checkSignalResult = plc.ReadBool(camIODict["L"]["Result"].Address);
                        if (!checkSignalResult.IsSuccess)
                        {
                            ShowMessage($"结果信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                            return;
                        }

                        if (checkSignalResult.Content == bResult)
                        {
                            ShowMessage($"输出Result信号{bResult}");
                            break;
                        }

                        if (attempt == PlcWriteMaxAttempts)
                        {
                            ShowMessage($"结果信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{bResult}，最后读回值：{checkSignalResult.Content}", Color.Red);
                            return;
                        }

                        ShowMessage($"结果信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                        Thread.Sleep(10);
                    }
                    Thread.Sleep(50);
                    for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                    {
                        if (stop) return;

                        var resultOk = plc.Write(camIODict["L"]["ResultOK"].Address, bResult);
                        if (!resultOk.IsSuccess)
                        {
                            ShowMessage($"{Resources.LanguageDic.check_result_ok_write_fail}，错误码：{resultOk.ErrorCode}，错误信息：{resultOk.Message}", Color.Red);
                            return;
                        }

                        Thread.Sleep(10);
                        var checkSignalResult = plc.ReadBool(camIODict["L"]["ResultOK"].Address);
                        if (!checkSignalResult.IsSuccess)
                        {
                            ShowMessage($"ResultOK信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                            return;
                        }

                        if (checkSignalResult.Content == bResult)
                        {
                            ShowMessage($"输出ResultOK信号{bResult}");
                            break;
                        }

                        if (attempt == PlcWriteMaxAttempts)
                        {
                            ShowMessage($"ResultOK 信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{bResult}，最后读回值：{checkSignalResult.Content}", Color.Red);
                            return;
                        }

                        ShowMessage($"ResultOK 信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                        Thread.Sleep(10);
                    }
                    Thread.Sleep(50);
                    for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                    {
                        if (stop) return;

                        var resultNg = plc.Write(camIODict["L"]["ResultNG"].Address, !bResult);
                        if (!resultNg.IsSuccess)
                        {
                            ShowMessage($"{Resources.LanguageDic.check_result_ng_write_fail}，错误码：{resultNg.ErrorCode}，错误信息：{resultNg.Message}", Color.Red);
                            return;
                        }

                        Thread.Sleep(10);
                        var checkSignalResult = plc.ReadBool(camIODict["L"]["ResultNG"].Address);
                        if (!checkSignalResult.IsSuccess)
                        {
                            ShowMessage($"ResultNG信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                            return;
                        }

                        if (checkSignalResult.Content == !bResult)
                        {
                            ShowMessage($"输出ResultNG信号{!bResult}");
                            break;
                        }

                        if (attempt == PlcWriteMaxAttempts)
                        {
                            ShowMessage($"ResultNG 信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{!bResult}，最后读回值：{checkSignalResult.Content}", Color.Red);
                            return;
                        }

                        ShowMessage($"ResultNG 信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                        Thread.Sleep(10);
                    }
                    Thread.Sleep(50);
                    for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                    {
                        if (stop) return;

                        var checkFinishResult = plc.Write(camIODict["L"]["Check_Finish"].Address, true);
                        if (!checkFinishResult.IsSuccess)
                        {
                            ShowMessage($"{Resources.LanguageDic.check_result_readable_write_fail}，错误码：{checkFinishResult.ErrorCode}，错误信息：{checkFinishResult.Message}", Color.Red);
                            return;
                        }

                        Thread.Sleep(10);
                        var checkSignalResult = plc.ReadBool(camIODict["L"]["Check_Finish"].Address);
                        if (!checkSignalResult.IsSuccess)
                        {
                            ShowMessage($"检测完成信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                            return;
                        }

                        if (checkSignalResult.Content == true)
                        {
                            ShowMessage($"输出检测完成信号{true}");
                            break;
                        }

                        if (attempt == PlcWriteMaxAttempts)
                        {
                            ShowMessage($"检测完成信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{true}，最后读回值：{checkSignalResult.Content}", Color.Red);
                            return;
                        }

                        ShowMessage($"检测完成信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                        Thread.Sleep(10);
                    }
                    Thread.Sleep(50);
                    for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                    {
                        if (stop) return;

                        var clearRunningResult = plc.Write(camIODict["L"]["Running"].Address, false);
                        if (!clearRunningResult.IsSuccess)
                        {
                            ShowMessage($"{Resources.LanguageDic.running_write_fail}，错误码：{clearRunningResult.ErrorCode}，错误信息：{clearRunningResult.Message}", Color.Red);
                            return;
                        }

                        Thread.Sleep(10);
                        var checkSignalResult = plc.ReadBool(camIODict["L"]["Running"].Address);
                        if (!checkSignalResult.IsSuccess)
                        {
                            ShowMessage($"运行中信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                            return;
                        }

                        if (checkSignalResult.Content == false)
                        {
                            ShowMessage($"输出运行中信号{false}");
                            break;
                        }

                        if (attempt == PlcWriteMaxAttempts)
                        {
                            ShowMessage($"运行中信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{false}，最后读回值：{checkSignalResult.Content}", Color.Red);
                            return;
                        }

                        ShowMessage($"运行中信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                        Thread.Sleep(10);
                    }

                    Thread.Sleep(50);

                    lblSysStatus.BeginInvoke(new Action(() =>
                    {
                        lblSysStatus.Text = $"{Resources.LanguageDic.finish}";
                        lblSysStatus.BackColor = Color.White;
                        labelResult.Text = bResult ? "OK" : "NG";
                        labelResult.BackColor = bResult ? Color.Green : Color.Red;
                    }));

                    ShowMessage($"{Resources.LanguageDic.wait_for_read_signal}");
                    while (true)
                    {
                        if (stop) return;
                        var val = plc.ReadBool(camIODict["L"]["Readed"].Address);
                        if (val.IsSuccess)
                        {
                            if (val.Content == true)
                            {
                                ShowMessage($"{Resources.LanguageDic.reserve_read_signal}");
                                break;
                            }
                        }
                        else
                        {
                            ShowMessage($"{Resources.LanguageDic.read_signal_read_fail}，错误码：{val.ErrorCode}，错误信息：{val.Message}", Color.Red);
                            return;
                        }
                        var abort = plc.ReadBool(camIODict["L"]["Reset"].Address);
                        if (!abort.IsSuccess)
                        {
                            ShowMessage($"{Resources.LanguageDic.reset_signal_read_fail}，错误码：{abort.ErrorCode}，错误信息：{abort.Message}", Color.Red);
                            return;
                        }
                        if (bAbort || abort.Content)
                        {
                            bAbort = true;
                            ShowMessage($"{Resources.LanguageDic.reserve_reset_signal}", Color.Yellow);
                            break;
                        }
                        Thread.Sleep(50);
                    }
                    sp.Stop();
                    ShowMessage($"{Resources.LanguageDic.use_time}" + (sp.ElapsedMilliseconds / 1000f).ToString("0.00") + "s");
                    Thread.Sleep(500);
                }
            }
            catch (Exception ex)
            {
                ShowMessage(ex.ToString(), Color.Red);
            }
            finally
            {
                stop = true;
                alive.Enabled = false;
                threadSaveImage?.Join();
                if (taskL != null)
                {
                    while (!taskL.IsCompleted)
                    {
                        Thread.Sleep(7);
                    }
                }
                if (taskR != null)
                {
                    while (!taskR.IsCompleted)
                    {
                        Thread.Sleep(7);
                    }
                }
                //if (sp.IsOpen)
                //{
                //    sp.Close();
                //}
                foreach (var cam in 相机.Values)
                {
                    cam?.Close();
                }
                //plc?.ConnectClose();
                StopState();
            }
        }

        /// <summary>
        /// 执行单侧机器人检测任务：等待点位和拍照到位信号，读取机器人位姿、采图匹配并计算坐标，
        /// 完成 PLC 拍照握手，收集本侧检测结果；通信失败日志保留对应请求的错误码和错误信息。
        /// </summary>
        /// <param name="path">当前检测轮次的图像保存目录；启用存图时应为有效路径，图像按现有队列交给存图线程处理。</param>
        /// <param name="cam">本侧已打开的相机对象，不能为 null；采图期间须保持有效，由调用方管理连接生命周期。</param>
        /// <param name="robot">本侧已连接的机器人接口，应能返回有效的六维位姿和六轴角度；由调用方管理其生命周期。</param>
        /// <param name="camSetting">本侧相机标定和匹配参数；调用方应使其与车型参数对应，未配置场景沿用现有缺参处理。</param>
        /// <param name="carSetting">本侧车型及测点参数；可为 null，此时按缺参分支拍照显示并标记检测异常。</param>
        /// <param name="oLM">本侧温漂模型；可为 null。非空时使用关节角计算补偿位姿，是否采用补偿结果由现有配置决定。</param>
        /// <param name="camName">本侧相机标识，通常为 L 或 R，用于日志、界面和存图命名，须与设备配置一致。</param>
        /// <param name="IO">本侧 PLC 地址表，不能为 null，须包含点位号、点位反馈、到位、末点和拍照完成等当前流程使用的信号。</param>
        /// <param name="point3d">输出按点位号索引的检测坐标，单位为毫米；进入方法时新建，提前退出时可能为空或仅包含部分结果。</param>
        /// <param name="point3dBase">输出用于坐标重建的基准点名义坐标，单位为毫米；进入方法时新建，仅收集有效匹配的基准点。</param>
        /// <param name="sqlValuePairs">输出按点位号索引的数据库字段和值；进入方法时新建，提前退出时可能仅包含已完成的测点。</param>
        /// <param name="检测异常">输入输出的检测有效标志；沿用调用方初值，发生缺参、匹配或计算异常时置为 false。</param>
        /// <param name="数据超差">输入输出的尺寸合格标志；沿用调用方初值，任一轴偏差超出测点上下限时置为 false。</param>
        /// <remarks>
        /// 由本侧后台任务调用；同侧相机和参数在任务结束前须保持有效，调用方应等待任务结束后读取输出集合。
        /// 与另一侧任务和心跳共用 PLC。反馈点位号和拍照完成信号最多写入五次，
        /// 读写失败或达到读回校验上限时设置 robotStop 后退出，由主流程结束当前检测。
        /// 本方法不关闭调用方传入的设备和模型；未在内部处理的异常由外层 Task 保存并由主流程检查。
        /// </remarks>
        private void RobotRun(string path, BaslerCamera.Cam cam,IRobot robot, CamSetting camSetting, CarSetting carSetting, OLM oLM, string camName,
            Dictionary<string, IoAddress> IO, out Dictionary<int, Point3D> point3d, out Dictionary<int, Point3D> point3dBase, out Dictionary<int, Dictionary<string, string>> sqlValuePairs,
            ref bool 检测异常, ref bool 数据超差)
        {
            point3d = new Dictionary<int, Point3D>();
            point3dBase = new Dictionary<int, Point3D>();
            Dictionary<int, Point3D> point3dRobot = new Dictionary<int, Point3D>();
            Dictionary<int, Point3D> point3dCam = new Dictionary<int, Point3D>();
            Dictionary<int, Point3D> point3dModel = new Dictionary<int, Point3D>();

            sqlValuePairs = new Dictionary<int, Dictionary<string, string>>();
            int pictureBoxIndex = 0;
            System.Diagnostics.Stopwatch sp = new System.Diagnostics.Stopwatch();
            while (true)
            {
                pictureBoxIndex++;

                ShowMessage(camName + $"{Resources.LanguageDic.wait_for_point_NO}");

                if (stop) return;
                if (robotStop) return;

                sp.Restart();
                //等点位号

                //if (!pointNumList.IsSuccess)
                //{
                //    ShowMessage(camName + $"{Resources.LanguageDic.Point_number_reading_failed}", Color.Red);
                //    return;
                //}

                int pointNum = 0;
                while (true)
                {
                    if (stop) return;
                    if (robotStop) return;

                    var pointNumList = plc.ReadInt16(IO["Check_Point_NO"].Address);
                    if (pointNumList.IsSuccess)
                    {
                        if (pointNumList.Content != 0)
                        {
                            pointNum = (int)(pointNumList.Content);
                            ShowMessage($"{camName} {Resources.LanguageDic.success_get_point_NO} {pointNum}，{Resources.LanguageDic.use_time2}{sp.ElapsedMilliseconds}ms");
                            break;
                        }
                    }
                    else
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.fail_get_point_NO}，错误码：{pointNumList.ErrorCode}，错误信息：{pointNumList.Message}", Color.Red);
                        //return;
                    }
                    var abort = plc.ReadBool(camIODict["L"]["Reset"].Address);
                    if (!abort.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.reset_signal_read_fail}，错误码：{abort.ErrorCode}，错误信息：{abort.Message}", Color.Red);
                        //return;
                    }
                    if (bAbort || abort.Content)
                    {
                        bAbort = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.reserve_reset_signal}", Color.Yellow);
                        //return;
                    }
                    Thread.Sleep(100);
                }

                //点位号反馈
                for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                {
                    if (stop || robotStop) return;

                    var writepointNumList = plc.Write(IO["Feedback_Check_Point_NO"].Address, pointNum);
                    if (!writepointNumList.IsSuccess)
                    {
                        robotStop = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.Point_number_writing_failed}，错误码：{writepointNumList.ErrorCode}，错误信息：{writepointNumList.Message}", Color.Red);
                        return;
                    }

                    Thread.Sleep(10);
                    var checkSignalResult = plc.ReadInt16(IO["Feedback_Check_Point_NO"].Address);
                    if (!checkSignalResult.IsSuccess)
                    {
                        robotStop = true;
                        ShowMessage($"反馈检测点信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                        return;
                    }

                    if (checkSignalResult.Content == pointNum)
                    {
                        ShowMessage($"输出反馈检测点信号{pointNum}");
                        break;
                    }

                    if (attempt == PlcWriteMaxAttempts)
                    {
                        robotStop = true;
                        ShowMessage($"{camName} 反馈检测点信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{pointNum}，最后读回值：{checkSignalResult.Content}", Color.Red);
                        return;
                    }

                    ShowMessage($"{camName} 反馈检测点信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                    Thread.Sleep(10);
                }

                ShowMessage(camName + $"{Resources.LanguageDic.Waiting_for_the_signal_that_the_camera_posture_is_in_place}ON");

                sp.Restart();

                //等姿态到位
                while (true)
                {
                    if (stop) return;
                    if (robotStop) return;

                    var val = plc.ReadBool(IO["Arrive_Photo_Spot"].Address);
                    if (val.IsSuccess)
                    {
                        if (val.Content == true)
                        {
                            ShowMessage($"{camName}{Resources.LanguageDic.reserve_the_signal_that_the_camera_posture_is_in_place}ON，{Resources.LanguageDic.use_time2}{sp.ElapsedMilliseconds}ms");
                            break;
                        }
                    }
                    else
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.Photo_posture_in_place_signal_reading_failed}，错误码：{val.ErrorCode}，错误信息：{val.Message}", Color.Red);
                        //return;
                    }
                    var abort = plc.ReadBool(camIODict["L"]["Reset"].Address);
                    if (!abort.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.reset_signal_read_fail}，错误码：{abort.ErrorCode}，错误信息：{abort.Message}", Color.Red);
                        //return;
                    }
                    if (bAbort || abort.Content)
                    {
                        bAbort = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.reserve_reset_signal}", Color.Yellow);
                        //return;
                    }
                    Thread.Sleep(100);
                }
                //读取点位号
                //var point = plc.ReadBool(IO.点位号1, 4);
                //if (!point.IsSuccess)
                //{
                //    ShowMessage(camName + $"{Resources.LanguageDic.Point_number_reading_failed}", Color.Red);
                //    return;
                //}
                //int pointNum = 0;
                //pointNum += point.Content[0] ? 1 : 0;
                //pointNum += point.Content[1] ? 2 : 0;
                //pointNum += point.Content[2] ? 4 : 0;
                //pointNum += point.Content[3] ? 8 : 0;

                //获取机器人姿态
                HPose Pose;
                HTuple Angle;
                Pose = new HPose();
                Angle = new HTuple();
                if (robot != null)
                {
                    bool rt = robot.ReadPose(out Pose);
                    if (!rt)
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.Read_pose_fail},{robot.ErrMsg}", Color.Red);

                        // 尝试再读一次
                        ShowMessage(camName + $"{Resources.LanguageDic.Read_pose_again},{robot.ErrMsg}");
                        rt = robot.ReadPose(out Pose);
                        if (!rt)
                        {
                            ShowMessage(camName + $"{Resources.LanguageDic.Read_pose_fail},{robot.ErrMsg}", Color.Red);
                            robotStop = true;

                            return;
                        }
                    }
                    bool rt2 = robot.ReadAngle(out Angle);
                    if (!rt2)
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.read_robot_angle_fail},{robot.ErrMsg}", Color.Red);

                        // 尝试再读一次
                        ShowMessage(camName + $"{Resources.LanguageDic.Read_angel_again},{robot.ErrMsg}");
                        rt2 = robot.ReadAngle(out Angle);
                        if (!rt2)
                        {
                            ShowMessage(camName + $"{Resources.LanguageDic.read_robot_angle_fail},{robot.ErrMsg}", Color.Red);
                            robotStop = true;

                            return;
                        }
                    }
                }


                ShowMessage(camName + $"Robot Pose:(x:{Pose[0].D},y:{Pose[1].D},z:{Pose[2].D},rx:{Pose[3].D},ry:{Pose[4].D},rz:{Pose[5].D})");
                ShowMessage(camName + $"Robot Angle:(A1:{Angle[0].D},A2:{Angle[1].D},A3:{Angle[2].D},A4:{Angle[3].D},A5:{Angle[4].D},A6:{Angle[5].D})");

                // 后面看要不要用这个测出来的坐标
                double robotXOpt = 0, robotYOpt = 0, robotZOpt = 0, robotRXOpt = 0, robotRYOpt = 0, robotRZOpt = 0;
                //调用温漂函数
                if (oLM != null)
                {
                    oLM.run(true, Angle[0].D, Angle[1].D, Angle[2].D, Angle[3].D, Angle[4].D, Angle[5].D, out robotXOpt, out robotYOpt, out robotZOpt, out robotRXOpt, out robotRYOpt, out robotRZOpt);

                    if (robot_Type == Robot_Type.Kawasaki)
                    {

                        //zyz 转 xyz
                        double transformRX = 0, transformRY = 0, transformRz = 0;
                        int robot_r_type = 2;   //机器人的坐标系类型，0为xyz，1为zyx，2为zyz
                        int alg_r_type = 0;      //相机的坐标系类型，默认都是0，0为xyz，1为zyx，2为zyz

                        Tool.transformCartPose2(robotRXOpt, robotRYOpt, robotRZOpt, robot_r_type, ref transformRX, ref transformRY, ref transformRz, alg_r_type);

                        robotRXOpt = (float)transformRX;
                        robotRYOpt = (float)transformRY;
                        robotRZOpt = (float)transformRz;
                    }
                }
                ShowMessage(camName + $"oLM Pose:(x:{robotXOpt},y:{robotYOpt},z:{robotZOpt},rx:{robotRXOpt},ry:{robotRYOpt},rz:{robotRZOpt})");

                //给取像点赋值,如果后面有需要，要替代掉pose
                HPose transformPose;
                transformPose = new HPose(robotRXOpt, robotRYOpt, robotRZOpt, robotRXOpt, robotRYOpt, robotRZOpt, "Rp+T", "abg", "point");
                if (isUseOLM)
                {
                    //最好加个判断
                    Pose = transformPose;
                }
                //改成毫米单位
                Pose[0] = Pose[0] * 1000;
                Pose[1] = Pose[1] * 1000;
                Pose[2] = Pose[2] * 1000;

                ShowMessage(camName + $"Robot Pose:(x:{Pose[0].D},y:{Pose[1].D},z:{Pose[2].D},rx:{Pose[3].D},ry:{Pose[4].D},rz:{Pose[5].D})");

                //是否末点
                var endPoint = plc.ReadBool(IO["End_of_Check_Points"].Address);
                if (!endPoint.IsSuccess)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.Trajectory_endpoint_reading_failed}，错误码：{endPoint.ErrorCode}，错误信息：{endPoint.Message}", Color.Red);
                    robotStop = true;

                    return;
                }
                ShowMessage(camName + $"{Resources.LanguageDic.reserve_end_point}" + pointNum);

                if (endPoint.Content)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.end_point}");
                }

                formShow?.UpData灯(camName, true);///////////////////////////////////

                //采图，计算
                HImage hImage2D = null;
                HImage hImageLight = null;
                HImage hImage2D匹配图 = null;
                HImage hImageLight匹配图 = null;
                float Px0 = 0, Py0 = 0, Px1 = 0, Py1 = 0, Px2 = 0, Py2 = 0; // 0是2D点的匹配结果，1、2是激光图拐角点的匹配结果

                bool led匹配 = false;
                bool light匹配1 = false;
                bool light匹配2 = false;
                sp.Restart();
                try
                {
                    if (carSetting == null || !carSetting.gSets.ContainsKey(pointNum))//该车型或该测点未做参数,只拍照显示
                    {
                        Thread.Sleep(1000);//到位后延时拍照
                        ShowMessage($"{camName}_{pointNum} {Resources.LanguageDic.para_has_not_made}", Color.Yellow);
                        检测异常 = false;
                        //激光图
                        //Led_Light(camName, false, true);
                        if (cam.SetExposure(600))
                        {
                            cam.SetLine1Inverter(true);
                            Thread.Sleep(20);
                            cam.OneShot(out hImageLight);
                            cam.SetLine1Inverter(false);

                            if (hImageLight != null)
                            {
                                formShow?.UpDataCamImage(hImageLight, camName + pictureBoxIndex);//////////////////////////
                            }
                            else
                            {
                                ShowMessage(camName + $"{Resources.LanguageDic.cam1_fail}", Color.Red);
                            }
                        }
                        else
                        {
                            ShowMessage(camName + $"{Resources.LanguageDic.set_cam1_export_fail}", Color.Red);
                        }
                        Thread.Sleep(20);
                        //平面图
                        //Led_Light(camName, true, false);
                        if (cam.SetExposure(4000))
                        {
                            cam.SetLine2Inverter(true);

                            Thread.Sleep(20);
                            cam.OneShot(out hImage2D);
                            cam.SetLine2Inverter(false);

                            if (hImage2D != null)
                            {
                                formShow?.UpDataCamImage(hImage2D, camName + pictureBoxIndex);//////////////////////////
                            }
                            else
                            {
                                ShowMessage(camName + $"{Resources.LanguageDic.cam0_fail}", Color.Red);
                            }
                        }
                        else
                        {
                            ShowMessage(camName + $"{Resources.LanguageDic.set_cam0_export_fail}", Color.Red);
                        }
                    }
                    else//该车型已做参数
                    {
                        Thread.Sleep(carSetting.gSets[pointNum].sleepTime);//到位后延时拍照

                        if (carSetting.gSets[pointNum].type != "棱" && carSetting.gSets[pointNum].type != "槽")//不是棱、不是槽不可以跳过
                        {
                            //平面图
                            //Led_Light(camName, true, false);
                            if (cam.SetExposure(carSetting.gSets[pointNum].ledExposure))
                            {
                                cam.SetLine2Inverter(true);

                                Thread.Sleep(20);
                                cam.OneShot(out hImage2D);
                                cam.SetLine2Inverter(false);

                                if (hImage2D != null)
                                {
                                    //formShow?.UpDataCamImage(hImage2D, camName + pictureBoxIndex);//////////////////////////
                                    try
                                    {
                                        //匹配计算
                                        if (camSetting != null)
                                        {
                                            HImage map = hImage2D.MapImage(camSetting.mapImage);
                                            if (carSetting.rectangle0.ContainsKey(pointNum) && carSetting.ShapeModels0.ContainsKey(pointNum))
                                            {
                                                if (carSetting.FindPxPy(map, carSetting.rectangle0[pointNum], carSetting.ShapeModels0[pointNum], carSetting.gSets[pointNum].score0, carSetting.modeCenter0[pointNum].X, carSetting.modeCenter0[pointNum].Y, ref Px0, ref Py0, out double dx, out double dy))
                                                {
                                                    led匹配 = true;
                                                    ShowMessage($"{camName}_{pointNum}_0 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                                }
                                                else
                                                {
                                                    ShowMessage($"{camName}_{pointNum}_0 {Resources.LanguageDic.Match_fail}", Color.Red);
                                                    检测异常 = false;
                                                }
                                                hImage2D匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle0[pointNum], carSetting.modeCenter0[pointNum].X, carSetting.modeCenter0[pointNum].Y, Px0, Py0, carSetting.ShapeModels0[pointNum]);
                                                formShow?.UpDataCamImage(hImage2D匹配图, camName + pictureBoxIndex);/////////////////////////
                                            }
                                            else if (carSetting.rectangle0.ContainsKey(pointNum) && carSetting.Models0.ContainsKey(pointNum))
                                            {
                                                if (carSetting.FindPxPy(map, carSetting.rectangle0[pointNum], carSetting.Models0[pointNum], carSetting.gSets[pointNum].score0, carSetting.modeCenter0[pointNum].X, carSetting.modeCenter0[pointNum].Y, ref Px0, ref Py0, out double dx, out double dy))
                                                {
                                                    led匹配 = true;
                                                    ShowMessage($"{camName}_{pointNum}_0 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                                }
                                                else
                                                {
                                                    ShowMessage($"{camName}_{pointNum}_0 {Resources.LanguageDic.Match_fail}", Color.Red);
                                                    检测异常 = false;
                                                }
                                                hImage2D匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle0[pointNum], carSetting.modeCenter0[pointNum].X, carSetting.modeCenter0[pointNum].Y, Px0, Py0);
                                                formShow?.UpDataCamImage(hImage2D匹配图, camName + pictureBoxIndex);/////////////////////////
                                            }
                                            else
                                            {
                                                ShowMessage($"{camName}_{pointNum}_0 {Resources.LanguageDic.para_has_not_made}", Color.Yellow);
                                                检测异常 = false;
                                            }
                                        }
                                        else
                                        {
                                            ShowMessage($"{camName} {Resources.LanguageDic.no_cam_calib}", Color.Red);
                                            检测异常 = false;
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        ShowMessage($"{camName}_{pointNum}_0 {Resources.LanguageDic.match_error}:{ex}", Color.Red);
                                        检测异常 = false;
                                    }
                                }
                                else
                                {
                                    ShowMessage(camName + $"{Resources.LanguageDic.cam0_fail}", Color.Red);
                                    检测异常 = false;
                                }
                            }
                            else
                            {
                                ShowMessage(camName + $"{Resources.LanguageDic.set_cam0_export_fail}", Color.Red);
                                检测异常 = false;
                            }
                        }
                        Thread.Sleep(20);

                        //激光图
                        //Led_Light(camName, false, true);
                        if (cam.SetExposure(carSetting.gSets[pointNum].lightExposure))
                        {
                            cam.SetLine1Inverter(true);

                            Thread.Sleep(20);
                            cam.OneShot(out hImageLight);
                            cam.SetLine1Inverter(false);

                            if (hImageLight != null)
                            {
                                //图像处理
                                if (carSetting.gSets[pointNum].lightDilationEnable)
                                {
                                    ShowMessage(camName + $"图像预处理");

                                    HImage imageMax;
                                    imageMax = hImageLight.GrayDilationRect(carSetting.gSets[pointNum].lightDilationSize, carSetting.gSets[pointNum].lightDilationSize);

                                    hImageLight = imageMax;

                                }

                                //formShow?.UpDataCamImage(hImageLight, camName + pictureBoxIndex);//////////////////////////
                                try
                                {
                                    //匹配计算
                                    if (camSetting != null)
                                    {
                                        int flag = 0;
                                        HImage map = hImageLight.MapImage(camSetting.mapImage);

                                        //判断用哪种方式 , 0是模板匹配，1是用直接用激光值
                                        if (carSetting.gSets[pointNum].locationLightMode == 0)
                                        {
                                            if (carSetting.rectangle1.ContainsKey(pointNum) && carSetting.Models1.ContainsKey(pointNum))
                                            {
                                                if (carSetting.FindPxPy(map, carSetting.rectangle1[pointNum], carSetting.Models1[pointNum], carSetting.gSets[pointNum].score1, carSetting.modeCenter1[pointNum].X, carSetting.modeCenter1[pointNum].Y, ref Px1, ref Py1, out double dx, out double dy))
                                                {
                                                    light匹配1 = true;
                                                    ShowMessage($"{camName}_{pointNum}_1 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                                }
                                                else
                                                {
                                                    ShowMessage($"{camName}_{pointNum}_1 {Resources.LanguageDic.Match_fail}", Color.Red);
                                                    检测异常 = false;
                                                }
                                                flag += 1;
                                            }
                                            else
                                            {
                                                ShowMessage($"{camName}_{pointNum}_1 {Resources.LanguageDic.no_model}", Color.Yellow);
                                                检测异常 = false;
                                            }

                                            if (carSetting.gSets[pointNum].type != "棱")//不是棱不可跳过
                                            {
                                                if (carSetting.rectangle2.ContainsKey(pointNum) && carSetting.Models2.ContainsKey(pointNum))
                                                {
                                                    if (carSetting.FindPxPy(map, carSetting.rectangle2[pointNum], carSetting.Models2[pointNum], carSetting.gSets[pointNum].score2, carSetting.modeCenter2[pointNum].X, carSetting.modeCenter2[pointNum].Y, ref Px2, ref Py2, out double dx, out double dy))
                                                    {
                                                        light匹配2 = true;
                                                        ShowMessage($"{camName}_{pointNum}_2 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                                    }
                                                    else
                                                    {
                                                        ShowMessage($"{camName}_{pointNum}_2 {Resources.LanguageDic.Match_fail}", Color.Red);
                                                        检测异常 = false;
                                                    }
                                                    flag += 2;
                                                }
                                                else
                                                {
                                                    ShowMessage($"{camName}_{pointNum}_2 {Resources.LanguageDic.no_model}", Color.Yellow);
                                                    检测异常 = false;
                                                }
                                            }

                                        }
                                        else 
                                        { 
                                            if (led匹配)
                                            {
                                                if (carSetting.rectangle1.ContainsKey(pointNum))
                                                {

                                                    if (carSetting.FindPxPy(map, carSetting.rectangle1[pointNum], -carSetting.gSets[pointNum].distanceThre, carSetting.gSets[pointNum].score1,
                                                        carSetting.modeCenter1[pointNum].X, carSetting.modeCenter1[pointNum].Y, Px0, ref Px1, ref Py1, out double dx, out double dy))
                                                    {
                                                        light匹配1 = true;
                                                        ShowMessage($"{camName}_{pointNum}_1 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                                    }
                                                    else
                                                    {
                                                        ShowMessage($"{camName}_{pointNum}_1 {Resources.LanguageDic.Match_fail}", Color.Red);
                                                        检测异常 = false;
                                                    }
                                                    flag += 1;
                                                }
                                                if (carSetting.gSets[pointNum].type != "棱")//不是棱不可跳过
                                                {
                                                    if (carSetting.rectangle2.ContainsKey(pointNum) )
                                                    {
                                                        if (carSetting.FindPxPy(map, carSetting.rectangle2[pointNum], carSetting.gSets[pointNum].distanceThre, carSetting.gSets[pointNum].score2,
                                                            carSetting.modeCenter2[pointNum].X, carSetting.modeCenter2[pointNum].Y, Px0, ref Px2, ref Py2, out double dx, out double dy))
                                                        {
                                                            light匹配2 = true;
                                                            ShowMessage($"{camName}_{pointNum}_2 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                                        }
                                                        else
                                                        {
                                                            ShowMessage($"{camName}_{pointNum}_2 {Resources.LanguageDic.Match_fail}", Color.Red);
                                                            检测异常 = false;
                                                        }
                                                        flag += 2;
                                                    }
                                                    else
                                                    {
                                                        ShowMessage($"{camName}_{pointNum}_2 {Resources.LanguageDic.no_model}", Color.Yellow);
                                                        检测异常 = false;
                                                    }
                                                }


                                            }
                                            else 
                                            {
                                                检测异常 = false;
                                            }
                                               
                                        }



                                        if (flag == 1)
                                        {
                                            hImageLight匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle1[pointNum], carSetting.modeCenter1[pointNum].X, carSetting.modeCenter1[pointNum].Y, Px1, Py1);
                                        }
                                        else if (flag == 2)
                                        {
                                            hImageLight匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle2[pointNum], carSetting.modeCenter2[pointNum].X, carSetting.modeCenter2[pointNum].Y, Px2, Py2);
                                        }
                                        else if (flag == 3)
                                        {
                                            hImageLight匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle1[pointNum], carSetting.modeCenter1[pointNum].X, carSetting.modeCenter1[pointNum].Y, Px1, Py1, carSetting.rectangle2[pointNum], carSetting.modeCenter2[pointNum].X, carSetting.modeCenter2[pointNum].Y, Px2, Py2);
                                        }

                                        if (hImageLight匹配图 != null)
                                        {
                                            formShow?.UpDataCamImage(hImageLight匹配图, camName + pictureBoxIndex);/////////////////////////
                                        }
                                    }
                                    else
                                    {
                                        ShowMessage($"{camName} {Resources.LanguageDic.no_cam_calib}", Color.Red);
                                        检测异常 = false;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    ShowMessage($"{camName}_{pointNum}_1 {Resources.LanguageDic.match_error}:{ex.Message}", Color.Red);
                                    检测异常 = false;
                                }
                            }
                            else
                            {
                                ShowMessage(camName + $"{Resources.LanguageDic.cam1_fail}", Color.Red);
                                检测异常 = false;
                            }
                        }
                        else
                        {
                            ShowMessage(camName + $"{Resources.LanguageDic.set_cam1_export_fail}", Color.Red);
                            检测异常 = false;
                        }

                        //图片显示
                        if (hImageLight != null)
                        {
                            formShow?.UpDataCamImage(hImageLight, camName + pictureBoxIndex);//////////////////////////
                        }
                        if (hImage2D != null)
                        {
                            formShow?.UpDataCamImage(hImage2D, camName + pictureBoxIndex);//////////////////////////
                        }

                    }
                }
                catch (Exception ex)
                {
                    ShowMessage($"{camName}_{pointNum} {Resources.LanguageDic.take_photo_error}:{ex}", Color.Red);
                    检测异常 = false;
                }

                //Led_Light(camName, false, false);
                ShowMessage($"{camName}_{pointNum}{Resources.LanguageDic.take_photo_finish}，{Resources.LanguageDic.use_time2}{sp.ElapsedMilliseconds}ms");
                for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                {
                    if (stop || robotStop) return;

                    var acqFinishOnResult = plc.Write(IO["Acq_Finish"].Address, true);
                    if (!acqFinishOnResult.IsSuccess)
                    {
                        robotStop = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.take_photo_finish_write_fail}，错误码：{acqFinishOnResult.ErrorCode}，错误信息：{acqFinishOnResult.Message}", Color.Red);
                        return;
                    }

                    Thread.Sleep(10);
                    var checkSignalResult = plc.ReadBool(IO["Acq_Finish"].Address);
                    if (!checkSignalResult.IsSuccess)
                    {
                        robotStop = true;
                        ShowMessage($"取像完成信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                        return;
                    }

                    if (checkSignalResult.Content == true)
                    {
                        ShowMessage($"输出取像完成信号{true}");
                        break;
                    }

                    if (attempt == PlcWriteMaxAttempts)
                    {
                        robotStop = true;
                        ShowMessage($"{camName} 取像完成信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{true}，最后读回值：{checkSignalResult.Content}", Color.Red);
                        return;
                    }

                    ShowMessage($"{camName} 取像完成信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                    Thread.Sleep(10);
                }

                ShowMessage(camName + $"{Resources.LanguageDic.Waiting_for_the_signal_that_the_camera_posture_is_in_place}OFF");
                sp.Restart();
                while (true)
                {
                    if (stop) return;
                    if (robotStop) return;

                    var val = plc.ReadBool(IO["Arrive_Photo_Spot"].Address);
                    if (val.IsSuccess)
                    {
                        if (val.Content == false)
                        {
                            ShowMessage($"{camName}{Resources.LanguageDic.reserve_the_signal_that_the_camera_posture_is_in_place}OFF，耗时{sp.ElapsedMilliseconds}ms");
                            break;
                        }
                    }
                    else
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.Photo_posture_in_place_signal_reading_failed}，错误码：{val.ErrorCode}，错误信息：{val.Message}", Color.Red);
                        //return;
                    }
                    var abort = plc.ReadBool(camIODict["L"]["Reset"].Address);
                    if (!abort.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.reset_signal_read_fail}，错误码：{abort.ErrorCode}，错误信息：{abort.Message}", Color.Red);
                        //return;
                    }
                    if (bAbort || abort.Content)
                    {
                        bAbort = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.reserve_reset_signal}", Color.Yellow);
                        //return;
                    }
                    Thread.Sleep(10);
                }

                //复位

                //反馈点位号
                for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                {
                    if (stop || robotStop) return;

                    var clearPointNumberResult = plc.Write(IO["Feedback_Check_Point_NO"].Address, 0);
                    if (!clearPointNumberResult.IsSuccess)
                    {
                        robotStop = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.Point_number_writing_failed}，错误码：{clearPointNumberResult.ErrorCode}，错误信息：{clearPointNumberResult.Message}", Color.Red);
                        return;
                    }

                    Thread.Sleep(10);
                    var checkSignalResult = plc.ReadInt16(IO["Feedback_Check_Point_NO"].Address);
                    if (!checkSignalResult.IsSuccess)
                    {
                        robotStop = true;
                        ShowMessage($"反馈检测点信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                        return;
                    }

                    if (checkSignalResult.Content == 0)
                    {
                        ShowMessage($"输出反馈检测点信号{0}");
                        break;
                    }

                    if (attempt == PlcWriteMaxAttempts)
                    {
                        robotStop = true;
                        ShowMessage($"{camName} 反馈检测点信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{0}，最后读回值：{checkSignalResult.Content}", Color.Red);
                        return;
                    }

                    ShowMessage($"{camName} 反馈检测点信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                    Thread.Sleep(10);
                }
                Thread.Sleep(50);
                //拍照完成
                for (int attempt = 1; attempt <= PlcWriteMaxAttempts; attempt++)
                {
                    if (stop || robotStop) return;

                    var acqFinishOnResult = plc.Write(IO["Acq_Finish"].Address, false);
                    if (!acqFinishOnResult.IsSuccess)
                    {
                        robotStop = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.take_photo_finish_write_fail}，错误码：{acqFinishOnResult.ErrorCode}，错误信息：{acqFinishOnResult.Message}", Color.Red);
                        return;
                    }

                    Thread.Sleep(10);
                    var checkSignalResult = plc.ReadBool(IO["Acq_Finish"].Address);
                    if (!checkSignalResult.IsSuccess)
                    {
                        robotStop = true;
                        ShowMessage($"取像完成信号读取失败，错误码：{checkSignalResult.ErrorCode}，错误信息：{checkSignalResult.Message}", Color.Red);
                        return;
                    }

                    if (checkSignalResult.Content == false)
                    {
                        ShowMessage($"输出取像完成信号{false}");
                        break;
                    }

                    if (attempt == PlcWriteMaxAttempts)
                    {
                        robotStop = true;
                        ShowMessage($"{camName} 取像完成信号写入{PlcWriteMaxAttempts}次后仍未确认，目标值：{false}，最后读回值：{checkSignalResult.Content}", Color.Red);
                        return;
                    }

                    ShowMessage($"{camName} 取像完成信号读回值与目标值不一致，准备第{attempt + 1}次写入", Color.Red);
                    Thread.Sleep(10);
                }

                ShowMessage(camName + $"{Resources.LanguageDic.Start_calculating_coordinates}");
                sp.Restart();
                double X = 0, Y = 0, Z = 0;
                Dictionary<string, string> 测点数据表 = new Dictionary<string, string>();
                bool b有数据 = false;

                ShowMessage(camName + $"Start runMatch");

                runMatch(camSetting, carSetting, camName,ref point3dCam, ref point3dRobot, ref point3dModel, ref point3dBase, ref 检测异常, pointNum, Pose, Px0, Py0, Px1, Py1, Px2, Py2, led匹配, light匹配1, light匹配2, ref X, ref Y, ref Z, 测点数据表, ref b有数据);

                if (b有数据)
                {
                    ShowMessage(camName + $" b get data");

                    try
                    {
                        point3d.Add(pointNum, new Point3D(X, Y, Z));

                        double dx = X - carSetting.gSets[pointNum].X;
                        double dy = Y - carSetting.gSets[pointNum].Y;
                        double dz = Z - carSetting.gSets[pointNum].Z;
                        double dd = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        ShowMessage($"{camName}_{pointNum} dx = {dx:0.000}mm, dy = {dy:0.000}mm, dz = {dz:0.000}mm, dd = {dd:0.000}mm");

                        dataGridViewShow.BeginInvoke(new Action(() =>
                        {
                            int index = dataGridViewShow.Rows.Add(camName + pointNum, X.ToString("0.000"), Y.ToString("0.000"), Z.ToString("0.000"), dx.ToString("0.000"), dy.ToString("0.000"), dz.ToString("0.000"), dd.ToString("0.000"));
                            if (dx < carSetting.gSets[pointNum].minDX || dx > carSetting.gSets[pointNum].maxDX)
                            {
                                dataGridViewShow.Rows[index].Cells[4].Style.BackColor = Color.Red;
                            }
                            if (dy < carSetting.gSets[pointNum].minDY || dy > carSetting.gSets[pointNum].maxDY)
                            {
                                dataGridViewShow.Rows[index].Cells[5].Style.BackColor = Color.Red;
                            }
                            if (dz < carSetting.gSets[pointNum].minDZ || dz > carSetting.gSets[pointNum].maxDZ)
                            {
                                dataGridViewShow.Rows[index].Cells[6].Style.BackColor = Color.Red;
                            }
                        }));
                        if (dx < carSetting.gSets[pointNum].minDX || dx > carSetting.gSets[pointNum].maxDX)
                        {
                            数据超差 = false;
                        }
                        if (dy < carSetting.gSets[pointNum].minDY || dy > carSetting.gSets[pointNum].maxDY)
                        {
                            数据超差 = false;
                        }
                        if (dz < carSetting.gSets[pointNum].minDZ || dz > carSetting.gSets[pointNum].maxDZ)
                        {
                            数据超差 = false;
                        }

                        formShow?.UpDataXYZ(point3d[pointNum], camName + pointNum);////////////////////////

                        测点数据表.Add("时间", dateTimeNow.ToString("yyyy-MM-dd HH:mm:ss"));
                        测点数据表.Add("相机名", camName);
                        测点数据表.Add("点位号", pointNum.ToString());
                        测点数据表.Add("X", X.ToString("0.000"));
                        测点数据表.Add("Y", Y.ToString("0.000"));
                        测点数据表.Add("Z", Z.ToString("0.000"));
                        测点数据表.Add("DX", dx.ToString("0.000"));
                        测点数据表.Add("DY", dy.ToString("0.000"));
                        测点数据表.Add("DZ", dz.ToString("0.000"));
                        测点数据表.Add("DD", dd.ToString("0.000"));

                        sqlValuePairs.Add(pointNum, 测点数据表);
                    }
                    catch (Exception ex)
                    {
                        ShowMessage(camName + $"result process error：{ex.Message}",Color.Red);
                        robotStop = true;

                        return;
                    }

                }
                else
                {
                    ShowMessage(camName + $" b no data");
                }


                ShowMessage($"{camName}{Resources.LanguageDic.Coordinate_calculation_completed}，{Resources.LanguageDic.use_time2}{sp.ElapsedMilliseconds}ms");
                sp.Stop();
                formShow?.UpData灯(camName, false);/////////////////////////////////

                if (!bDry_mode)
                {
                    try
                    {
                        if (otherSet.isSaveImage)
                        {
                            //存图
                            //ShowMessage($"{camName}_{pointNum:00} 开始存图");
                            //hImage2D?.WriteImage("png 1", 0, $"{path}\\{camName}_{pointNum:00}_0.png");
                            //hImage2D匹配图?.WriteImage("jpeg 80", 0, $"{path}\\{camName}_{pointNum:00}_0p.jpg");
                            //hImageLight?.WriteImage("png 1", 0, $"{path}\\{camName}_{pointNum:00}_1.png");
                            //hImageLight匹配图?.WriteImage("jpeg 80", 0, $"{path}\\{camName}_{pointNum:00}_1p.jpg");
                            //ShowMessage($"{camName}_{pointNum:00} 存图完成");

                            ShowMessage($"{camName}_{pointNum:00} {Resources.LanguageDic.Start_storing_images_into_memory}");
                            lock (lockSaveImage)
                            {
                                if (ListImageKeys.Count < 120)
                                {
                                    {
                                        string key = $"{path}\\{camName}_{pointNum:00}_0.png";
                                        ListImageKeys.Add(key);
                                        DicImages.Add(key, hImage2D);
                                    }
                                    {
                                        string key = $"{path}\\{camName}_{pointNum:00}_0p.jpg";
                                        ListImageKeys.Add(key);
                                        DicImages.Add(key, hImage2D匹配图);
                                    }
                                    {
                                        string key = $"{path}\\{camName}_{pointNum:00}_1.png";
                                        ListImageKeys.Add(key);
                                        DicImages.Add(key, hImageLight);
                                    }
                                    {
                                        string key = $"{path}\\{camName}_{pointNum:00}_1p.jpg";
                                        ListImageKeys.Add(key);
                                        DicImages.Add(key, hImageLight匹配图);
                                    }
                                }
                                else
                                {
                                    ShowMessage($"{camName}_{pointNum:00} {ListImageKeys.Count}{Resources.LanguageDic.pix_not_save_to_hard_disk_in_memory}，{Resources.LanguageDic.skip_this_save_image}", Color.Yellow);
                                }
                            }
                            ShowMessage($"{camName}_{pointNum:00} {Resources.LanguageDic.Image_storage_into_memory_completed}");
                        }
                    }
                    catch (Exception ex)
                    {
                        ShowMessage($"{camName}_{pointNum} {Resources.LanguageDic.save_pic_error}：{ex}", Color.Red);
                    }
                }

                if (endPoint.Content)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.Process_ended}");
                    break;
                }
            }
        }

        private void runMatch(CamSetting camSetting, CarSetting carSetting, string camName, ref Dictionary<int, Point3D> point3dCam, ref Dictionary<int, Point3D> point3dRobot,ref Dictionary<int, Point3D> point3dModel, ref Dictionary<int, Point3D> point3dBase, ref bool 检测异常, int pointNum, HPose Pose, 
            float Px0, float Py0, float Px1, float Py1, float Px2, float Py2, bool led匹配, bool light匹配1, bool light匹配2, ref double X, ref double Y, ref double Z,
            Dictionary<string, string> 测点数据表, ref bool b有数据)
        {
            try
            {
                //ShowMessage(camName + $"开始 runMatch");
                if (light匹配1 && carSetting.gSets[pointNum].type == "棱")
                {
                    if (camSetting.GetZFromLight(Px1, Py1, out float camZ) && camSetting.GetXYFromLight(Px1, Py1, camZ, out float camX, out float camY))
                    {
                        //相机转工具
                        double toolX = camSetting.cam2Tool.AffineTransPoint3d(camX, camY, camZ, out double toolY, out double toolZ);

                        // 转为mm为单位
                        double toolX_mm = toolX * 1000;
                        double toolY_mm = toolY * 1000;
                        double toolZ_mm = toolZ * 1000;

                        //工具转基座标
                        //HHomMat3D 工具转基座标 = new HPose(carSetting.gSets[pointNum].pX, carSetting.gSets[pointNum].pY, carSetting.gSets[pointNum].pZ,
                        //    carSetting.gSets[pointNum].pRX, carSetting.gSets[pointNum].pRY, carSetting.gSets[pointNum].pRZ, "Rp+T", "gba", "point").PoseToHomMat3d();
                        HHomMat3D 工具转基座标 = Pose.PoseToHomMat3d(); //改为用当前获取的机器人坐标

                        double rbX = 工具转基座标.AffineTransPoint3d(toolX_mm, toolY_mm, toolZ_mm, out double rbY, out double rbZ);


                        point3dCam.Add(pointNum, new Point3D(camX, camY, camZ));

                        point3dRobot.Add(pointNum, new Point3D(rbX, rbY, rbZ));

                        //基座标转车身
                        double carX = carSetting.robot2Car.AffineTransPoint3d(rbX, rbY, rbZ, out double carY, out double carZ);


                        //车身加补偿
                        X = carX + carSetting.gSets[pointNum].offsetX;
                        Y = carY + carSetting.gSets[pointNum].offsetY;
                        Z = carZ + carSetting.gSets[pointNum].offsetZ;
                        
                        point3dModel.Add(pointNum, new Point3D(carSetting.gSets[pointNum].X, carSetting.gSets[pointNum].Y, carSetting.gSets[pointNum].Z));
                        if (carSetting.gSets[pointNum].isBase)//重建坐标用
                        {
                            point3dBase.Add(pointNum, new Point3D(carSetting.gSets[pointNum].X, carSetting.gSets[pointNum].Y, carSetting.gSets[pointNum].Z));
                        }

                        测点数据表.Add("相机X", camX.ToString("0.000"));
                        测点数据表.Add("相机Y", camY.ToString("0.000"));
                        测点数据表.Add("相机Z", camZ.ToString("0.000"));
                        测点数据表.Add("工具X", toolX.ToString("0.000"));
                        测点数据表.Add("工具Y", toolY.ToString("0.000"));
                        测点数据表.Add("工具Z", toolZ.ToString("0.000"));
                        测点数据表.Add("基座X", rbX.ToString("0.000"));
                        测点数据表.Add("基座Y", rbY.ToString("0.000"));
                        测点数据表.Add("基座Z", rbZ.ToString("0.000"));
                        测点数据表.Add("车身X", carX.ToString("0.000"));
                        测点数据表.Add("车身Y", carY.ToString("0.000"));
                        测点数据表.Add("车身Z", carZ.ToString("0.000"));

                        b有数据 = true;
                    }
                    else
                    {
                        ShowMessage($"{camName}_{pointNum}_1 {Resources.LanguageDic.The_photography_distance_exceeds_the_calibration_range}！", Color.Red);
                        检测异常 = false;
                    }
                }
                else if (light匹配1 && light匹配2 && carSetting.gSets[pointNum].type == "槽")
                {
                    if (camSetting.GetZFromLight(Px1, Py1, out float camZ1) && camSetting.GetXYFromLight(Px1, Py1, camZ1, out float camX1, out float camY1))
                    {
                        //相机转工具
                        double toolX1 = camSetting.cam2Tool.AffineTransPoint3d(camX1, camY1, camZ1, out double toolY1, out double toolZ1);

                        // 转为mm为单位
                        double toolX1_mm = toolX1 * 1000;
                        double toolY1_mm = toolY1 * 1000;
                        double toolZ1_mm = toolZ1 * 1000;

                        //工具转基座标
                        //HHomMat3D 工具转基座标 = new HPose(carSetting.gSets[pointNum].pX, carSetting.gSets[pointNum].pY, carSetting.gSets[pointNum].pZ,
                        //    carSetting.gSets[pointNum].pRX, carSetting.gSets[pointNum].pRY, carSetting.gSets[pointNum].pRZ, "Rp+T", "gba", "point").PoseToHomMat3d();
                        HHomMat3D 工具转基座标 = Pose.PoseToHomMat3d();

                        double rbX1 = 工具转基座标.AffineTransPoint3d(toolX1_mm, toolY1_mm, toolZ1_mm, out double rbY1, out double rbZ1);


                        //基座标转车身
                        double carX1 = carSetting.robot2Car.AffineTransPoint3d(rbX1, rbY1, rbZ1, out double carY1, out double carZ1);

                        if (camSetting.GetZFromLight(Px2, Py2, out float camZ2) && camSetting.GetXYFromLight(Px2, Py2, camZ2, out float camX2, out float camY2))
                        {
                            //相机转工具
                            double toolX2 = camSetting.cam2Tool.AffineTransPoint3d(camX2, camY2, camZ2, out double toolY2, out double toolZ2);

                            // 转为mm为单位
                            double toolX2_mm = toolX2 * 1000;
                            double toolY2_mm = toolY2 * 1000;
                            double toolZ2_mm = toolZ2 * 1000;

                            //工具转基座标
                            //HHomMat3D 工具转基座标2 = new HPose(carSetting.gSets[pointNum].pX, carSetting.gSets[pointNum].pY, carSetting.gSets[pointNum].pZ,
                            //    carSetting.gSets[pointNum].pRX, carSetting.gSets[pointNum].pRY, carSetting.gSets[pointNum].pRZ, "Rp+T", "gba", "point").PoseToHomMat3d();
                            HHomMat3D 工具转基座标2 = Pose.PoseToHomMat3d();

                            double rbX2 = 工具转基座标2.AffineTransPoint3d(toolX2_mm, toolY2_mm, toolZ2_mm, out double rbY2, out double rbZ2);


                            point3dCam.Add(pointNum, new Point3D(camX2-camX1, camY2-camY1, camZ2-camZ1));


                            point3dRobot.Add(pointNum, new Point3D(rbX2 - rbX1, rbY2 - rbY1, rbZ2 - rbZ1));

                            //基座标转车身
                            double carX2 = carSetting.robot2Car.AffineTransPoint3d(rbX2, rbY2, rbZ2, out double carY2, out double carZ2);

                            //车身加补偿
                            X = carX2 - carX1 + carSetting.gSets[pointNum].offsetX;
                            Y = carY2 - carY1 + carSetting.gSets[pointNum].offsetY;
                            Z = carZ2 - carZ1 + carSetting.gSets[pointNum].offsetZ;

                            point3dModel.Add(pointNum, new Point3D(carSetting.gSets[pointNum].X, carSetting.gSets[pointNum].Y, carSetting.gSets[pointNum].Z));

                            //if (carSetting.gSets[pointNum].isBase)//重建坐标用
                            //{
                            //    point3dBase.Add(pointNum, new Point3D(carSetting.gSets[pointNum].X, carSetting.gSets[pointNum].Y, carSetting.gSets[pointNum].Z));
                            //}



                            测点数据表.Add("相机X", camX2.ToString("0.000"));
                            测点数据表.Add("相机Y", camY2.ToString("0.000"));
                            测点数据表.Add("相机Z", camZ2.ToString("0.000"));
                            测点数据表.Add("工具X", toolX2.ToString("0.000"));
                            测点数据表.Add("工具Y", toolY2.ToString("0.000"));
                            测点数据表.Add("工具Z", toolZ2.ToString("0.000"));
                            测点数据表.Add("基座X", rbX2.ToString("0.000"));
                            测点数据表.Add("基座Y", rbY2.ToString("0.000"));
                            测点数据表.Add("基座Z", rbZ2.ToString("0.000"));
                            测点数据表.Add("车身X", carX2.ToString("0.000"));
                            测点数据表.Add("车身Y", carY2.ToString("0.000"));
                            测点数据表.Add("车身Z", carZ2.ToString("0.000"));

                            b有数据 = true;
                        }
                        else
                        {
                            ShowMessage($"{camName}_{pointNum}_2 {Resources.LanguageDic.The_photography_distance_exceeds_the_calibration_range}！", Color.Red);
                            检测异常 = false;
                        }
                    }
                    else
                    {
                        ShowMessage($"{camName}_{pointNum}_1 {Resources.LanguageDic.The_photography_distance_exceeds_the_calibration_range}！", Color.Red);
                        检测异常 = false;
                    }
                }
                else if (led匹配 && light匹配1 && light匹配2)//孔
                {
                    //转换相机坐标
                    if (camSetting.GetZFromLight(Px1, Py1, out float z1))
                    {
                        if (camSetting.GetZFromLight(Px2, Py2, out float z2))
                        {
                            float camZ = (z1 + z2) / 2;
                            if (camSetting.GetXYFromLight(Px0, Py0, camZ, out float camX, out float camY))
                            {
                                //相机转工具
                                double toolX = camSetting.cam2Tool.AffineTransPoint3d(camX, camY, camZ, out double toolY, out double toolZ);

                                // 转为mm为单位
                                double toolX_mm = toolX * 1000;
                                double toolY_mm = toolY * 1000;
                                double toolZ_mm = toolZ * 1000;

                                //工具转基座标
                                //HHomMat3D 工具转基座标 = new HPose(carSetting.gSets[pointNum].pX, carSetting.gSets[pointNum].pY, carSetting.gSets[pointNum].pZ,
                                //    carSetting.gSets[pointNum].pRX, carSetting.gSets[pointNum].pRY, carSetting.gSets[pointNum].pRZ, "Rp+T", "gba", "point").PoseToHomMat3d();
                                HHomMat3D 工具转基座标 = Pose.PoseToHomMat3d();
                                double rbX = 工具转基座标.AffineTransPoint3d(toolX_mm, toolY_mm, toolZ_mm, out double rbY, out double rbZ);

                                //HTuple hv_PoseOutTemp;
                                //HOperatorSet.CreatePose(toolX_mm, toolY_mm, toolZ_mm, 0, 0, 0, "Rp+T", "abg", "point", out hv_PoseOutTemp);

                                //HOperatorSet.PoseCompose(Pose, hv_PoseOutTemp, out HTuple hv_PoseOutTempTransform);

                                point3dCam.Add(pointNum, new Point3D(camX, camY, camZ));

                                point3dRobot.Add(pointNum, new Point3D(rbX, rbY, rbZ));

                                //基座标转车身
                                double carX = carSetting.robot2Car.AffineTransPoint3d(rbX, rbY, rbZ, out double carY, out double carZ);

                                //车身加补偿
                                X = carX + carSetting.gSets[pointNum].offsetX;
                                Y = carY + carSetting.gSets[pointNum].offsetY;
                                Z = carZ + carSetting.gSets[pointNum].offsetZ;

                                point3dModel.Add(pointNum, new Point3D(carSetting.gSets[pointNum].X, carSetting.gSets[pointNum].Y, carSetting.gSets[pointNum].Z));
                                if (carSetting.gSets[pointNum].isBase)//重建坐标用
                                {
                                    point3dBase.Add(pointNum, new Point3D(carSetting.gSets[pointNum].X, carSetting.gSets[pointNum].Y, carSetting.gSets[pointNum].Z));
                                }

                                测点数据表.Add("相机X", camX.ToString("0.000"));
                                测点数据表.Add("相机Y", camY.ToString("0.000"));
                                测点数据表.Add("相机Z", camZ.ToString("0.000"));
                                测点数据表.Add("工具X", toolX.ToString("0.000"));
                                测点数据表.Add("工具Y", toolY.ToString("0.000"));
                                测点数据表.Add("工具Z", toolZ.ToString("0.000"));
                                测点数据表.Add("基座X", rbX.ToString("0.000"));
                                测点数据表.Add("基座Y", rbY.ToString("0.000"));
                                测点数据表.Add("基座Z", rbZ.ToString("0.000"));
                                测点数据表.Add("车身X", carX.ToString("0.000"));
                                测点数据表.Add("车身Y", carY.ToString("0.000"));
                                测点数据表.Add("车身Z", carZ.ToString("0.000"));

                                b有数据 = true;
                            }
                            else
                            {
                                ShowMessage($"{camName}_{pointNum}_0 {Resources.LanguageDic.The_photography_distance_exceeds_the_calibration_range}！", Color.Red);
                                检测异常 = false;
                            }
                        }
                        else
                        {
                            ShowMessage($"{camName}_{pointNum}_2 {Resources.LanguageDic.Laser_coordinates_exceed_the_calibration_range}！", Color.Red);
                            检测异常 = false;
                        }
                    }
                    else
                    {
                        ShowMessage($"{camName}_{pointNum}_1 {Resources.LanguageDic.Laser_coordinates_exceed_the_calibration_range}！", Color.Red);
                        检测异常 = false;
                    }
                }

                //ShowMessage(camName + $"完成 runMatch");
            }
            catch (Exception ex)
            {
                检测异常 = false;
                ShowMessage($"{camName}_{pointNum} match error:{ex}", Color.Red);
            }

         }

        /// <summary>
        /// 采集单侧温漂标定数据：等待 PLC 点位和拍照到位信号，读取机器人位姿并保存标定图像，
        /// 完成拍照握手，直至收到末点；通信失败日志附带本次请求的错误码和错误信息。
        /// </summary>
        /// <param name="path">当前轮次路径参数；现有实现使用 Data/TempareCalib 下的固定目录保存数据，不使用该参数。</param>
        /// <param name="cam">本侧已打开的相机对象，不能为 null；标定采图期间须保持有效，由调用方管理连接生命周期。</param>
        /// <param name="robot">本侧已连接的机器人接口，不能为 null，需支持读取位姿和六轴角度，由调用方管理生命周期。</param>
        /// <param name="camSetting">本侧相机标定参数；可为 null，非空时使用 mapImage 生成采集图像的校正图像。</param>
        /// <param name="carSetting">本侧标定车型参数，不能为 null，测点集合须已配置，用于划分上下位采集目录。</param>
        /// <param name="camName">本侧相机标识，通常为 L 或 R，用于日志、显示及标定目录命名，须与配置一致。</param>
        /// <param name="IO">本侧 PLC 地址表，不能为 null，须包含点位号、点位反馈、到位、末点和拍照完成等使用到的信号。</param>
        /// <remarks>
        /// 由本侧后台任务执行，会创建标定目录并写入图像、位姿和关节数据；调用方应避免并发写入同一组标定文件。
        /// 与另一侧和心跳共用 PLC，沿用现有同步及失败退出规则；方法不关闭传入设备，未处理的异常交由外层 Task 保存。
        /// </remarks>
        private void RobotRunTempareCalib(string path, BaslerCamera.Cam cam,IRobot robot, CamSetting camSetting, CarSetting carSetting, string camName, Dictionary<string, IoAddress> IO)
        {
            int pictureBoxIndex = 0;
            System.Diagnostics.Stopwatch sp = new System.Diagnostics.Stopwatch();
            while (true)
            {
                pictureBoxIndex++;

                ShowMessage(camName + $"{Resources.LanguageDic.wait_for_point_NO}");

                if (stop) return;
                sp.Restart();
                //等点位号
                int pointNum = 0;
                while (true)
                {
                    if (stop) return;
                    var pointNumList = plc.ReadInt16(IO["Check_Point_NO"].Address);
                    if (pointNumList.IsSuccess)
                    {
                        if (pointNumList.Content != 0)
                        {
                            pointNum = (int)(pointNumList.Content);
                            ShowMessage($"{camName} {Resources.LanguageDic.success_get_point_NO} {pointNum}，{Resources.LanguageDic.use_time2}{sp.ElapsedMilliseconds}ms");
                            break;
                        }
                    }
                    else
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.fail_get_point_NO}，错误码：{pointNumList.ErrorCode}，错误信息：{pointNumList.Message}", Color.Red);
                        return;
                    }
                    var abort = plc.ReadBool(camIODict["L"]["Reset"].Address);
                    if (!abort.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.reset_signal_read_fail}，错误码：{abort.ErrorCode}，错误信息：{abort.Message}", Color.Red);
                        return;
                    }
                    if (bAbort || abort.Content)
                    {
                        bAbort = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.reserve_reset_signal}", Color.Yellow);
                        return;
                    }
                    Thread.Sleep(50);
                }

                //点位号反馈
                var writepointNumList = plc.Write(IO["Feedback_Check_Point_NO"].Address, pointNum);
                if (!writepointNumList.IsSuccess)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.Point_number_writing_failed}，错误码：{writepointNumList.ErrorCode}，错误信息：{writepointNumList.Message}", Color.Red);
                    return;
                }

                ShowMessage(camName + $"{Resources.LanguageDic.Waiting_for_the_signal_that_the_camera_posture_is_in_place}ON");

                sp.Restart();

                //等姿态到位
                while (true)
                {
                    if (stop) return;
                    var val = plc.ReadBool(IO["Arrive_Photo_Spot"].Address);
                    if (val.IsSuccess)
                    {
                        if (val.Content == true)
                        {
                            ShowMessage($"{camName}{Resources.LanguageDic.reserve_the_signal_that_the_camera_posture_is_in_place}ON，{Resources.LanguageDic.use_time2}{sp.ElapsedMilliseconds}ms");
                            break;
                        }
                    }
                    else
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.Photo_posture_in_place_signal_reading_failed}，错误码：{val.ErrorCode}，错误信息：{val.Message}", Color.Red);
                        return;
                    }
                    var abort = plc.ReadBool(camIODict["L"]["Reset"].Address);
                    if (!abort.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.reset_signal_read_fail}，错误码：{abort.ErrorCode}，错误信息：{abort.Message}", Color.Red);
                        return;
                    }
                    if (bAbort || abort.Content)
                    {
                        bAbort = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.reserve_reset_signal}", Color.Yellow);
                        return;
                    }
                    Thread.Sleep(50);
                }

                //获取机器人姿态
                //HTuple Pose, Angle;
                //Pose = new HTuple();
                //Angle = new HTuple();

                //var X = plc.ReadFloat(IO["X"].Address);
                //var Y = plc.ReadFloat(IO["Y"].Address);
                //var Z = plc.ReadFloat(IO["Z"].Address);
                //var RX = plc.ReadFloat(IO["RX"].Address);
                //var RY = plc.ReadFloat(IO["RY"].Address);
                //var RZ = plc.ReadFloat(IO["RZ"].Address);
                //var A1 = plc.ReadFloat(IO["A1"].Address);
                //var A2 = plc.ReadFloat(IO["A2"].Address);
                //var A3 = plc.ReadFloat(IO["A3"].Address);
                //var A4 = plc.ReadFloat(IO["A4"].Address);
                //var A5 = plc.ReadFloat(IO["A5"].Address);
                //var A6 = plc.ReadFloat(IO["A6"].Address);

                //if (!X.IsSuccess || !Y.IsSuccess || !Z.IsSuccess || !RX.IsSuccess || !RY.IsSuccess || !RZ.IsSuccess
                //    || !A1.IsSuccess || !A2.IsSuccess || !A3.IsSuccess || !A4.IsSuccess || !A5.IsSuccess || !A6.IsSuccess)
                //{
                //    ShowMessage(camName + $"{Resources.LanguageDic.Read_pose_fail}", Color.Red);
                //    return;
                //}
                //ShowMessage(camName + $" Pose:({X.Content},{Y.Content},{Z.Content},{RX.Content},{RY.Content},{RZ.Content})" + pointNum);
                //ShowMessage(camName + $" Joint:({A1.Content},{A2.Content},{A3.Content},{A4.Content},{A5.Content},{A6.Content})" + pointNum);

                //// 这里用的是kuka机器人，默认pose是xyz
                //HOperatorSet.CreatePose(X.Content, Y.Content, Z.Content, RX.Content, RY.Content, RZ.Content, "Rp+T", "gba", "point", out Pose);
                //Angle.Append(A1.Content);
                //Angle.Append(A2.Content);
                //Angle.Append(A3.Content);
                //Angle.Append(A4.Content);
                //Angle.Append(A5.Content);
                //Angle.Append(A6.Content);

                //获取机器人姿态
                HPose Pose;
                HTuple Angle;
                Pose = new HPose();
                Angle = new HTuple();

                bool rt = robot.ReadPose(out Pose);
                if (!rt)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.Read_pose_fail},{robot.ErrMsg}", Color.Red);

                    // 尝试再读一次
                    ShowMessage(camName + $"{Resources.LanguageDic.Read_pose_again},{robot.ErrMsg}");
                    rt = robot.ReadPose(out Pose);
                    if (!rt)
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.Read_pose_fail},{robot.ErrMsg}", Color.Red);
                        return;
                    }
                }
                bool rt2 = robot.ReadAngle(out Angle);
                if (!rt2)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.read_robot_angle_fail},{robot.ErrMsg}", Color.Red);

                    // 尝试再读一次
                    ShowMessage(camName + $"{Resources.LanguageDic.Read_angel_again},{robot.ErrMsg}");
                    rt2 = robot.ReadAngle(out Angle);
                    if (!rt2)
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.read_robot_angle_fail},{robot.ErrMsg}", Color.Red);
                        return;
                    }
                }
                ShowMessage(camName + $" Pose:({Pose[0]},{Pose[1]},{Pose[2]},{Pose[3]},{Pose[4]},{Pose[5]})" + pointNum);
                ShowMessage(camName + $" Joint:({Angle[0]},{Angle[1]},{Angle[2]},{Angle[3]},{Angle[4]},{Angle[5]})" + pointNum);

                //是否末点
                var endPoint = plc.ReadBool(IO["End_of_Check_Points"].Address);
                if (!endPoint.IsSuccess)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.Trajectory_endpoint_reading_failed}，错误码：{endPoint.ErrorCode}，错误信息：{endPoint.Message}", Color.Red);
                    return;
                }
                ShowMessage(camName + $"{Resources.LanguageDic.reserve_end_point}" + pointNum);

                if (endPoint.Content)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.end_point}");
                }

                formShow?.UpData灯(camName, true);///////////////////////////////////

                //采图，计算
                HImage hImage2D = null;
                HImage hImageLight = null;


                sp.Restart();
                try
                {
                    string dir, save2DImagePath, save2DTransformImagePath,
                        saveLightImagePath, saveLightTransformImagePath,
                        savePosePath, saveJointPath;
                    //判断是上位还是下位
                    if (pointNum > carSetting.gSets.Count / 2)
                    {

                        dir = $"./Data/TempareCalib/{camName}/dir2";
                    }
                    else
                    {
                        dir = $"./Data/TempareCalib/{camName}/dir1";
                    }
                    //创建文件夹
                    if (!Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    //文件保存路径
                    save2DImagePath = $"{dir}\\{pointNum}_0.png";


                    saveLightImagePath = $"{dir}\\{pointNum}_1.png";
                    save2DTransformImagePath = $"{dir}\\{pointNum}_0_transform.png";
                    saveLightTransformImagePath = $"{dir}\\{pointNum}_1_transform.png";

                    savePosePath = $"{dir}\\{pointNum}_robotPose.dat";
                    saveJointPath = $"{dir}\\{pointNum}_robotAngle.dat";



                    Thread.Sleep(carSetting.gSets[pointNum].sleepTime);//到位后延时拍照

                    //采集并保存激光图

                    if (cam.SetExposure(carSetting.gSets[pointNum].lightExposure))
                    {
                        cam.SetLine1Inverter(true);

                        Thread.Sleep(20);
                        cam.OneShot(out hImageLight);
                        cam.SetLine1Inverter(false);

                        if (hImageLight != null)
                        {
                            formShow?.UpDataCamImage(hImageLight, camName + pictureBoxIndex);//////////////////////////
                            try
                            {
                                //匹配计算
                                if (camSetting != null)
                                {
                                    int flag = 0;
                                    HImage map = hImageLight.MapImage(camSetting.mapImage);

                                    hImageLight.WriteImage("png 1", 0, saveLightImagePath);
                                    map.WriteImage("png 1", 0, saveLightTransformImagePath);

                                }
                                else
                                {
                                    ShowMessage($"{camName} {Resources.LanguageDic.no_cam_calib}", Color.Red);
                                }
                            }
                            catch (Exception ex)
                            {
                                ShowMessage($"{camName}_{pointNum}_1 {Resources.LanguageDic.match_error}:{ex.Message}", Color.Red);
                            }
                        }
                        else
                        {
                            ShowMessage(camName + $"{Resources.LanguageDic.cam1_fail}", Color.Red);
                        }
                    }
                    else
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.set_cam1_export_fail}", Color.Red);
                    }

                    //采集并保存2D图
                    if (cam.SetExposure(carSetting.gSets[pointNum].ledExposure))
                    {
                        cam.SetLine2Inverter(true);

                        Thread.Sleep(20);
                        cam.OneShot(out hImage2D);
                        cam.SetLine2Inverter(false);

                        if (hImage2D != null)
                        {
                            formShow?.UpDataCamImage(hImage2D, camName + pictureBoxIndex);//////////////////////////
                            try
                            {
                                //匹配计算
                                if (camSetting != null)
                                {
                                    int flag = 0;
                                    HImage map = hImage2D.MapImage(camSetting.mapImage);

                                    hImage2D.WriteImage("png 1", 0, save2DImagePath);
                                    map.WriteImage("png 1", 0, save2DTransformImagePath);

                                }
                                else
                                {
                                    ShowMessage($"{camName} {Resources.LanguageDic.no_cam_calib}", Color.Red);
                                }
                            }
                            catch (Exception ex)
                            {
                                ShowMessage($"{camName}_{pointNum}_1 {Resources.LanguageDic.match_error}:{ex.Message}", Color.Red);
                            }
                        }
                        else
                        {
                            ShowMessage(camName + $"{Resources.LanguageDic.cam1_fail}", Color.Red);
                        }
                    }
                    else
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.set_cam1_export_fail}", Color.Red);
                    }

                    //保存姿态文件
                    HOperatorSet.WritePose(Pose, savePosePath);
                    HOperatorSet.WriteTuple(Angle, saveJointPath);

                }
                catch (Exception ex)
                {
                    ShowMessage($"{camName}_{pointNum} {Resources.LanguageDic.take_photo_error}:{ex}", Color.Red);
                }

                //Led_Light(camName, false, false);
                ShowMessage($"{camName}_{pointNum}{Resources.LanguageDic.take_photo_finish}，{Resources.LanguageDic.use_time2}{sp.ElapsedMilliseconds}ms");

                var acqFinishOnResult = plc.Write(IO["Acq_Finish"].Address, true);
                if (!acqFinishOnResult.IsSuccess)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.take_photo_finish_write_fail}，错误码：{acqFinishOnResult.ErrorCode}，错误信息：{acqFinishOnResult.Message}", Color.Red);
                }
                else
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.take_photo_finish_write}ON");
                }
                ShowMessage(camName + $"{Resources.LanguageDic.Waiting_for_the_signal_that_the_camera_posture_is_in_place}OFF");
                sp.Restart();
                while (true)
                {
                    if (stop) return;
                    var val = plc.ReadBool(IO["Arrive_Photo_Spot"].Address);
                    if (val.IsSuccess)
                    {
                        if (val.Content == false)
                        {
                            ShowMessage($"{camName}{Resources.LanguageDic.reserve_the_signal_that_the_camera_posture_is_in_place}OFF，耗时{sp.ElapsedMilliseconds}ms");
                            break;
                        }
                    }
                    else
                    {
                        ShowMessage(camName + $"{Resources.LanguageDic.Photo_posture_in_place_signal_reading_failed}，错误码：{val.ErrorCode}，错误信息：{val.Message}", Color.Red);
                        return;
                    }
                    var abort = plc.ReadBool(camIODict["L"]["Reset"].Address);
                    if (!abort.IsSuccess)
                    {
                        ShowMessage($"{Resources.LanguageDic.reset_signal_read_fail}，错误码：{abort.ErrorCode}，错误信息：{abort.Message}", Color.Red);
                        return;
                    }
                    if (bAbort || abort.Content)
                    {
                        bAbort = true;
                        ShowMessage(camName + $"{Resources.LanguageDic.reserve_reset_signal}", Color.Yellow);
                        return;
                    }
                    Thread.Sleep(10);
                }

                //反馈点位号
                var clearPointNumberResult = plc.Write(IO["Feedback_Check_Point_NO"].Address, 0);
                if (!clearPointNumberResult.IsSuccess)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.Point_number_writing_failed}，错误码：{clearPointNumberResult.ErrorCode}，错误信息：{clearPointNumberResult.Message}", Color.Red);
                    return;
                }


                //拍照完成
                var acqFinishOffResult = plc.Write(IO["Acq_Finish"].Address, false);
                if (!acqFinishOffResult.IsSuccess)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.take_photo_finish_write_fail}，错误码：{acqFinishOffResult.ErrorCode}，错误信息：{acqFinishOffResult.Message}", Color.Red);
                }
                else
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.take_photo_finish_write}OFF");
                }

                formShow?.UpData灯(camName, false);/////////////////////////////////

                if (endPoint.Content)
                {
                    ShowMessage(camName + $"{Resources.LanguageDic.Process_ended}");
                    break;
                }
            }
        }



        object lockSaveImage = new object();
        List<string> ListImageKeys = new List<string>();
        Dictionary<string, HImage> DicImages = new Dictionary<string, HImage>();
        Thread threadSaveImage = null;
        void SaveImage()
        {
            System.Diagnostics.Stopwatch stopwatch = new System.Diagnostics.Stopwatch();
            while (!stop)
            {
                if (ListImageKeys.Count > 0)
                {
                    var path = ListImageKeys[0];

                    stopwatch.Restart();
                    bool bCreate = true;
                    try
                    {
                        string dir = Path.GetDirectoryName(path);
                        if (!Directory.Exists(dir))
                        {
                            Directory.CreateDirectory(dir);
                            ShowMessage($"{Resources.LanguageDic.create_dir}" + dir);
                        }
                    }
                    catch (Exception ex)
                    {
                        bCreate = false;
                        ShowMessage(ex.ToString(), Color.Red);
                    }
                    stopwatch.Stop();
                    long aTime = stopwatch.ElapsedMilliseconds;

                    stopwatch.Restart();
                    try
                    {
                        if (bCreate)
                        {
                            if (Path.GetExtension(path) == ".png")
                            {
                                DicImages[path]?.WriteImage("png 1", 0, path);
                            }
                            else
                            {
                                DicImages[path]?.WriteImage("jpeg 80", 0, path);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        ShowMessage($"{Resources.LanguageDic.save_img_error}" + ex.ToString(), Color.Red);
                    }
                    stopwatch.Stop();
                    long bTime = stopwatch.ElapsedMilliseconds;
                    lock (lockSaveImage)
                    {
                        ListImageKeys.RemoveAt(0);
                        DicImages[path]?.Dispose();
                        DicImages.Remove(path);
                        ShowMessage($"{path} {Resources.LanguageDic.Image_storage_into_memory_completed}，{Resources.LanguageDic.create_dir_use_time}{aTime}ms，{Resources.LanguageDic.save_pic_use_time}{bTime}ms，{Resources.LanguageDic.remain}{ListImageKeys.Count}{Resources.LanguageDic.fix}");
                    }
                }
                Thread.Sleep(100);
            }
        }

        object splock = new object();
        private void Led_Light(string name, bool led, bool light)
        {
            lock (splock)
            {
                try
                {
                    if (!sp.IsOpen)
                    {
                        sp.Open();
                    }
                    if (name == "L")
                    {
                        string send = light ? "SA1000#" : "SA0000#";
                        send += led ? "SB1000#" : "SB0000#";
                        sp.WriteLine(send);
                    }
                    else
                    {
                        string send = light ? "SC1000#" : "SC0000#";
                        send += led ? "SD1000#" : "SD0000#";
                        sp.WriteLine(send);
                    }
                }
                catch (Exception ex)
                {
                    ShowMessage($"{Resources.LanguageDic.Serial_port_sending_exception}：" + ex.Message, Color.Red);
                }

            }
        }
        object iolock = new object();
        //OperateResult Write(string dio, bool value)
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        OperateResult result;
        //        lock (iolock)
        //        {
        //            result = plc.Write(dio, value);
        //        }
        //        if (result.IsSuccess)
        //        {
        //            if (bTry)
        //            {
        //                bTry = false;
        //                ShowMessage($"{Resources.LanguageDic.signal_rewrite_success}", Color.Yellow);
        //            }

        //            //通过读取信号判断是否真的写入成功
        //            OperateResult<bool> readResult = ReadBool(dio);
        //            if (readResult.IsSuccess)
        //            {
        //                if (readResult.Content == value)
        //                {
        //                    return result;
        //                }
        //                else
        //                {
        //                    ShowMessage($"{Resources.LanguageDic.The_written_value_is_inconsistent_with_the_read_value}", Color.Yellow);
        //                    Thread.Sleep(50);
        //                }
        //            }
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"{Resources.LanguageDic.signal_rewrite_fail},{Resources.LanguageDic.repect_again}...：" + result.Message, Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}
        //OperateResult Write(string dio, short value)
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        OperateResult result;
        //        lock (iolock)
        //        {
        //            result = plc.Write(dio, value);
        //        }
        //        if (result.IsSuccess)
        //        {
        //            if (bTry)
        //            {
        //                bTry = false;
        //                ShowMessage($"{Resources.LanguageDic.signal_rewrite_success}", Color.Yellow);
        //            }

        //            //通过读取信号判断是否真的写入成功
        //            var readResult = ReadInt16(dio);
        //            if (readResult.IsSuccess)
        //            {
        //                if (readResult.Content == value)
        //                {
        //                    return result;
        //                }
        //                else
        //                {
        //                    ShowMessage($"{Resources.LanguageDic.The_written_value_is_inconsistent_with_the_read_value}", Color.Yellow);
        //                    Thread.Sleep(50);
        //                }
        //            }
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"{Resources.LanguageDic.signal_rewrite_fail},{Resources.LanguageDic.repect_again}...：" + result.Message, Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}
        //OperateResult Write(string dio, float value)
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        OperateResult result;
        //        lock (iolock)
        //        {
        //            result = plc.Write(dio, value);
        //        }
        //        if (result.IsSuccess)
        //        {
        //            if (bTry)
        //            {
        //                bTry = false;
        //                ShowMessage($"{Resources.LanguageDic.signal_rewrite_success}", Color.Yellow);
        //            }

        //            //通过读取信号判断是否真的写入成功
        //            var readResult = ReadFloat(dio);
        //            if (readResult.IsSuccess)
        //            {
        //                if (readResult.Content == value)
        //                {
        //                    return result;
        //                }
        //                else
        //                {
        //                    ShowMessage($"{Resources.LanguageDic.The_written_value_is_inconsistent_with_the_read_value}", Color.Yellow);
        //                    Thread.Sleep(50);
        //                }
        //            }
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"{Resources.LanguageDic.signal_rewrite_fail},{Resources.LanguageDic.repect_again}...：" + result.Message, Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}

        //OperateResult Write(string dio, String value)
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        OperateResult result;
        //        lock (iolock)
        //        {
        //            result = plc.Write(dio, value);
        //        }
        //        if (result.IsSuccess)
        //        {
        //            if (bTry)
        //            {
        //                bTry = false;
        //                ShowMessage($"{Resources.LanguageDic.signal_rewrite_success}", Color.Yellow);
        //            }

        //            //通过读取信号判断是否真的写入成功
        //            var readResult = ReadString(dio, (ushort)value.Length);
        //            if (readResult.IsSuccess)
        //            {
        //                if (readResult.Content == value)
        //                {
        //                    return result;
        //                }
        //                else
        //                {
        //                    ShowMessage($"{Resources.LanguageDic.The_written_value_is_inconsistent_with_the_read_value}", Color.Yellow);
        //                    Thread.Sleep(50);
        //                }
        //            }
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"{Resources.LanguageDic.signal_rewrite_fail},{Resources.LanguageDic.repect_again}...：" + result.Message, Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}


        //OperateResult<bool> ReadBool(string dio)
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        OperateResult<bool> result = plc.ReadBool(dio);
        //        if (result.IsSuccess)
        //        {
        //            if (bTry)
        //            {
        //                ShowMessage($"{Resources.LanguageDic.signal_read_again_success}", Color.Yellow);
        //            }
        //            return result;
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"{Resources.LanguageDic.signal_read_again_success}", Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //            //ConnectServer();
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}

        //OperateResult<short> ReadInt16(string dio)
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        OperateResult<short> result = plc.ReadInt16(dio);
        //        if (result.IsSuccess)
        //        {
        //            if (bTry)
        //            {
        //                ShowMessage($"{Resources.LanguageDic.signal_read_again_success}", Color.Yellow);
        //            }
        //            return result;
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"{Resources.LanguageDic.signal_read_again_success}", Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}

        //OperateResult<short[]> ReadInt16(string dio, ushort length)
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        OperateResult<short[]> result = plc.ReadInt16(dio, length);
        //        if (result.IsSuccess)
        //        {
        //            if (bTry)
        //            {
        //                ShowMessage($"{Resources.LanguageDic.signal_read_again_success}", Color.Yellow);
        //            }
        //            return result;
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"{Resources.LanguageDic.signal_read_again_success}", Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}

        //OperateResult<float> ReadFloat(string dio)
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        var result = plc.ReadFloat(dio);
        //        if (result.IsSuccess)
        //        {
        //            if (bTry)
        //            {
        //                ShowMessage($"{Resources.LanguageDic.signal_read_again_success}", Color.Yellow);
        //            }
        //            return result;
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"{Resources.LanguageDic.signal_read_again_success}", Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}

        //OperateResult<string> ReadString(string dio, ushort length)
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        OperateResult<string> result = plc.ReadString(dio, length);
        //        if (result.IsSuccess)
        //        {
        //            char[] data = result.Content.ToArray();
        //            for (int i = 1; i < data.Length; i += 2)
        //            {
        //                data[i - 1] = result.Content[i];
        //                data[i] = result.Content[i - 1];
        //            }
        //            result.Content = new string(data);
        //            if (bTry)
        //            {
        //                ShowMessage($"{Resources.LanguageDic.signal_read_again_success}", Color.Yellow);
        //            }
        //            return result;
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"{Resources.LanguageDic.signal_read_fail},{Resources.LanguageDic.repect_again}...：" + result.Message, Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}
        //OperateResult ConnectServer()
        //{
        //    bool bTry = false;
        //    while (true)
        //    {
        //        OperateResult result = plc.ConnectServer();
        //        if (result.IsSuccess)
        //        {
        //            if (bTry)
        //            {
        //                ShowMessage($"PLC{Resources.LanguageDic.connect_again_success}", Color.Yellow);
        //            }
        //            return result;
        //        }
        //        else
        //        {
        //            if (!bTry)
        //            {
        //                bTry = true;
        //                ShowMessage($"PLC{Resources.LanguageDic.connection_failed},{Resources.LanguageDic.repect_again}...：" + result.Message, Color.Yellow);
        //            }
        //            Thread.Sleep(1000);
        //        }
        //        if (stop)
        //        {
        //            return result;
        //        }
        //    }
        //}

        private void buttonStop_Click(object sender, EventArgs e)
        {
            stop = true;
            ShowMessage($"{Resources.LanguageDic.user_stop}", Color.Red);
        }
        /// <summary>
        /// 运行时控件启用状态
        /// </summary>
        void RunState()
        {
            robotStop = false;
            stop = false;
            buttonRun.Enabled = false;
            buttonStop.Enabled = true;
            groupBox1.Enabled = false;
            buttonTest.Enabled = false;
        }
        /// <summary>
        /// 停止时控件启用状态
        /// </summary>
        void StopState()
        {
            stop = true;
            buttonStop.BeginInvoke(new Action(() =>
            {
                lblSysStatus.Text = $"{Resources.LanguageDic.stop}";
                lblSysStatus.BackColor = Color.Red;
                buttonRun.Enabled = true;
                buttonStop.Enabled = false;
                groupBox1.Enabled = true;
                buttonTest.Enabled = true;

            }));
        }
        object olock = new object();
        void ShowMessage(string message)
        {
            ShowMessage(message, Color.White);
        }
        void ShowMessage(string message, Color backColor)
        {
            DateTime now = DateTime.Now;
            string day = now.ToString("yyyy-MM-dd");
            string time = now.ToString("HH:mm:ss.fff");
            try
            {
                dataGridViewLog.BeginInvoke(new Action(() =>
                {
                    if (dataGridViewLog.Rows.Count >= 1000)
                    {
                        dataGridViewLog.Rows.RemoveAt(dataGridViewLog.Rows.Count - 1);
                    }
                    dataGridViewLog.Rows.Insert(0);
                    dataGridViewLog.Rows[0].Cells[0].Value = day + " " + time;
                    dataGridViewLog.Rows[0].Cells[1].Value = message;
                    dataGridViewLog.Rows[0].DefaultCellStyle.BackColor = backColor;
                }));
            }
            catch { }
            lock (olock)
            {
                if (!Directory.Exists("RunLog"))
                {
                    Directory.CreateDirectory("RunLog");
                }
                using (StreamWriter writer = new StreamWriter("RunLog\\" + day + ".log", true))
                {
                    writer.WriteLine(time + " " + message);
                }
                if (backColor == Color.Red)
                {
                    try
                    {
                        File.AppendAllText("Error.log", now.ToString("yyyy-MM-dd HH:mm:ss  ") + message + "\r\n\r\n");
                    }
                    catch { }
                }
            }
        }

        private void FormRun_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!stop)
            {
                if (DialogResult.OK != MessageBox.Show($"{Resources.LanguageDic.software_is_running}，{Resources.LanguageDic.sure_exist}？", $"{Resources.LanguageDic.tip}", MessageBoxButtons.OKCancel))
                {
                    e.Cancel = true;
                    return;
                }
            }
            if (formShow != null && formShow.IsShow)
            {
                formShow.EnableClose = true;
                formShow.Invoke(new Action(() => { formShow.Close(); }));
            }

            StopState();
            //if (sp.IsOpen)
            //{
            //    sp.Close();
            //}

            //关闭plc通讯
            plcClose();

            while (mainThread != null && mainThread.ThreadState != ThreadState.Stopped)
            {
                Thread.Sleep(1);
            }
        }

        public static void SaveAsPly(HTuple hv_X, HTuple hv_Y, HTuple hv_Z, string filePath)
        {
            int count = hv_X.Length;

            var sb = new StringBuilder();
            sb.AppendLine("ply");
            sb.AppendLine("format ascii 1.0");
            sb.AppendLine($"element vertex {count}");
            sb.AppendLine("property float x");
            sb.AppendLine("property float y");
            sb.AppendLine("property float z");
            sb.AppendLine("end_header");

            for (int i = 0; i < count; i++)
            {
                double x = hv_X[i].D;
                double y = hv_Y[i].D;
                double z = hv_Z[i].D;

                // 过滤无效点（NaN 或 Inf）
                if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(z))
                    continue;
                if (double.IsInfinity(x) || double.IsInfinity(y) || double.IsInfinity(z))
                    continue;

                sb.AppendLine($"{x:F6} {y:F6} {z:F6}");
            }

            File.WriteAllText(filePath, sb.ToString());
        }

        #region 仿真
        Thread thread = null;
        private void buttonTest_Click(object sender, EventArgs e)
        {
            //仿真测试
            if(true)
            {
                if (thread != null && thread.IsAlive)
                {
                    return;
                }
                //RunState();
                thread = new Thread(() =>
                {
                    //threadSaveImage = new Thread(SaveImage);
                    //threadSaveImage.Start();

                    string simPath = textBox_simPath.Text;

                    //加载参数
                    if (预载车型参数)
                    {
                        车型号转名称.Clear();
                        车型参数.Clear();
                        车型参数排序key.Clear();
                        string[] carPaths = Directory.GetDirectories("Data\\Car");
                        foreach (var item in carPaths)
                        {
                            string dirName = Path.GetFileNameWithoutExtension(item);
                            string[] strings = dirName.Split('-');
                            if (strings.Length == 3 && int.TryParse(strings[0], out int 车型号) && int.TryParse(strings[1], out int 托盘号))
                            {
                                车型号转名称.Add(车型号, strings[2]);

                                Car car = new Car(dirName);
                                if (car.Load())
                                {
                                    车型参数.Add($"{车型号}-{托盘号}", car);
                                    车型参数排序key.Add($"{车型号}-{托盘号}");
                                    ShowMessage($"{dirName}{Resources.LanguageDic.para_load_success}");
                                }
                                else
                                {
                                    ShowMessage($"{dirName}{Resources.LanguageDic.para_load_fail}", Color.Red);
                                }
                            }
                        }
                    }

                    相机参数.Clear();
                    string[] camPaths = Directory.GetDirectories("Data\\Cam");
                    foreach (var item in camPaths)
                    {
                        string name = Path.GetFileNameWithoutExtension(item);

                        CamSetting camSet = new CamSetting(name);
                        if (camSet.Load(item))
                        {
                            相机参数.Add(name, camSet);
                            ShowMessage($"{name}{Resources.LanguageDic.cam}{Resources.LanguageDic.para_load_success}");
                        }
                        else
                        {
                            ShowMessage($"{name}{Resources.LanguageDic.cam}{Resources.LanguageDic.para_load_fail}", Color.Red);
                        }
                    }
                    dataGridViewShow.Invoke(new Action(() =>
                    {
                        dataGridViewShow.Rows.Clear();
                    }));

                    int pointNumMaxL = 0;//最大点位号
                    int pointNumMaxR = 0;//最大点位号


                    if (!预载车型参数)
                    {
                        string[] carPaths = Directory.GetDirectories("Data\\Car", $"{textBoxTestNum.Text}-*");
                        if (carPaths.Length > 0)
                        {
                            string dirName = Path.GetFileNameWithoutExtension(carPaths[0]);
                            string[] strings = dirName.Split('-');
                            if (strings.Length == 3 && int.TryParse(strings[0], out int 车型号) && int.TryParse(strings[1], out int 托盘号))
                            {
                                if (!车型号转名称.ContainsKey(车型号))
                                {
                                    车型号转名称.Add(车型号, strings[2]);
                                }
                                if (!车型参数.ContainsKey($"{车型号}-{托盘号}"))
                                {
                                    Car car = new Car(dirName);
                                    if (car.Load())
                                    {
                                        if (车型参数.Count >= 8)
                                        {
                                            车型参数.Remove(车型参数排序key[0]);
                                            车型参数排序key.Remove(车型参数排序key[0]);
                                        }
                                        //统计检测点数
                                        foreach (var item in car.car)
                                        {
                                            if (item.Key.StartsWith("L"))
                                            {
                                                pointNumMaxL  = item.Value.gSets.Count;
                                            }
                                            else if (item.Key.StartsWith("R"))
                                            {
                                                pointNumMaxR = item.Value.gSets.Count;
                                            }
                                        }

                                        车型参数.Add($"{车型号}-{托盘号}", car);
                                        车型参数排序key.Add($"{车型号}-{托盘号}");
                                        ShowMessage($"{dirName}{Resources.LanguageDic.para_load_success}");
                                    }
                                    else
                                    {
                                        ShowMessage($"{dirName}{Resources.LanguageDic.para_load_fail}", Color.Red);
                                    }
                                }
                                else
                                {
                                    Car car = 车型参数[$"{车型号}-{托盘号}"];
                                    //统计检测点数
                                    foreach (var item in car.car)
                                    {
                                        if (item.Key.StartsWith("L"))
                                        {
                                            pointNumMaxL = item.Value.gSets.Count;
                                        }
                                        else if (item.Key.StartsWith("R"))
                                        {
                                            pointNumMaxR = item.Value.gSets.Count;
                                        }
                                    }

                                    ShowMessage($"{dirName}{Resources.LanguageDic.para_already_load}", Color.Red);
                                }
                            }
                        }
                    }
                    if (!车型参数.ContainsKey(textBoxTestNum.Text))
                    {
                        MessageBox.Show("车型参数不存在");
                        return;
                    }

                    string carName = textBoxTestNum.Text.Split('-')[0];
                    if (int.TryParse(carName, out int num))
                    {
                        if (车型号转名称.ContainsKey(num))
                        {
                            carName = 车型号转名称[num];
                        }
                    }
                    string carNum = "P02345678";
                    formShow?.UpDataCamImage(null, "Clear");///////////////////////////
                    formShow?.UpDataCarInform(carName, carNum, pointNumMaxL, pointNumMaxR);/////////////////////////
                    Dictionary<int, Point3D> rbL = new Dictionary<int, Point3D>();
                    Dictionary<int, Point3D> point3dL = new Dictionary<int, Point3D>();
                    Dictionary<int, Point3D> point3dBaseL = new Dictionary<int, Point3D>();
                    {
                        string IOName = "L";
                        string[] files = Directory.GetFiles(simPath, "L_*_1.png");
                        Dictionary<int, Point3D> rb = rbL;
                        Dictionary<int, Point3D> point3d = point3dL;
                        Dictionary<int, Point3D> point3dBase = point3dBaseL;

                        taskL = Task.Run(new Action(() =>
                        {
                            仿真计算(IOName, files, point3d, point3dBase, rb);
                        }));
                    }

                    Dictionary<int, Point3D> rbR = new Dictionary<int, Point3D>();
                    Dictionary<int, Point3D> point3dR = new Dictionary<int, Point3D>();
                    Dictionary<int, Point3D> point3dBaseR = new Dictionary<int, Point3D>();
                    {
                        string IOName = "R";
                        string[] files = Directory.GetFiles(simPath, "R_*_1.png");
                        Dictionary<int, Point3D> rb = rbR;
                        Dictionary<int, Point3D> point3d = point3dR;
                        Dictionary<int, Point3D> point3dBase = point3dBaseR;

                        taskR = Task.Run(new Action(() =>
                        {
                            仿真计算(IOName, files, point3d, point3dBase, rb);
                        }));
                    }


                    // 重定位 结果显示
                    while (!(taskL.IsCompleted && taskR.IsCompleted))
                    {
                        Thread.Sleep(7);
                    }
                    if (point3dBaseL.Count() + point3dBaseR.Count() >= 3)
                    {
                        HTuple px = new HTuple();
                        HTuple py = new HTuple();
                        HTuple pz = new HTuple();
                        HTuple qx = new HTuple();
                        HTuple qy = new HTuple();
                        HTuple qz = new HTuple();
                        foreach (var item in point3dBaseL.Keys)
                        {
                            px.Append(point3dL[item].X);
                            py.Append(point3dL[item].Y);
                            pz.Append(point3dL[item].Z);
                            qx.Append(point3dBaseL[item].X);
                            qy.Append(point3dBaseL[item].Y);
                            qz.Append(point3dBaseL[item].Z);
                        }
                        foreach (var item in point3dBaseR.Keys)
                        {
                            px.Append(point3dR[item].X);
                            py.Append(point3dR[item].Y);
                            pz.Append(point3dR[item].Z);
                            qx.Append(point3dBaseR[item].X);
                            qy.Append(point3dBaseR[item].Y);
                            qz.Append(point3dBaseR[item].Z);
                        }
                        HHomMat3D hHomMat3D = new HHomMat3D();
                        hHomMat3D.VectorToHomMat3d("rigid", px, py, pz, qx, qy, qz);

                        Dictionary<int, Point3D> newPoint3dBaseL = new Dictionary<int, Point3D>();
                        foreach (var item in point3dL.Keys)
                        {
                            double nx = hHomMat3D.AffineTransPoint3d(point3dL[item].X, point3dL[item].Y, point3dL[item].Z, out double ny, out double nz);
                            newPoint3dBaseL.Add(item, new Point3D(nx, ny, nz));

                            //重新显示
                            string IOName = "L";
                            var carSetting = 车型参数[textBoxTestNum.Text].car[IOName];
                            double dx = nx - carSetting.gSets[item].X;
                            double dy = ny - carSetting.gSets[item].Y;
                            double dz = nz - carSetting.gSets[item].Z;
                            double dd = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                            dataGridViewShow.BeginInvoke(new Action(() =>
                            {
                                int index = dataGridViewShow.Rows.Add("*" + IOName + item, nx.ToString("0.000"), ny.ToString("0.000"), nz.ToString("0.000"), dx.ToString("0.000"), dy.ToString("0.000"), dz.ToString("0.000"), dd.ToString("0.000"));
                                if (dx < carSetting.gSets[item].minDX || dx > carSetting.gSets[item].maxDX)
                                {
                                    dataGridViewShow.Rows[index].Cells[4].Style.BackColor = Color.Red;
                                }
                                if (dy < carSetting.gSets[item].minDY || dy > carSetting.gSets[item].maxDY)
                                {
                                    dataGridViewShow.Rows[index].Cells[5].Style.BackColor = Color.Red;
                                }
                                if (dz < carSetting.gSets[item].minDZ || dz > carSetting.gSets[item].maxDZ)
                                {
                                    dataGridViewShow.Rows[index].Cells[6].Style.BackColor = Color.Red;
                                }
                            }));
                            formShow?.UpDataXYZ(new Point3D(nx, ny, nz), IOName + item);////////////////////////
                        }
                        Dictionary<int, Point3D> newPoint3dBaseR = new Dictionary<int, Point3D>();
                        foreach (var item in point3dR.Keys)
                        {
                            double nx = hHomMat3D.AffineTransPoint3d(point3dR[item].X, point3dR[item].Y, point3dR[item].Z, out double ny, out double nz);
                            newPoint3dBaseR.Add(item, new Point3D(nx, ny, nz));

                            //重新显示
                            string IOName = "R";
                            var carSetting = 车型参数[textBoxTestNum.Text].car[IOName];
                            double dx = nx - carSetting.gSets[item].X;
                            double dy = ny - carSetting.gSets[item].Y;
                            double dz = nz - carSetting.gSets[item].Z;
                            double dd = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                            dataGridViewShow.BeginInvoke(new Action(() =>
                            {
                                int index = dataGridViewShow.Rows.Add("*" + IOName + item, nx.ToString("0.000"), ny.ToString("0.000"), nz.ToString("0.000"), dx.ToString("0.000"), dy.ToString("0.000"), dz.ToString("0.000"), dd.ToString("0.000"));
                                if (dx < carSetting.gSets[item].minDX || dx > carSetting.gSets[item].maxDX)
                                {
                                    dataGridViewShow.Rows[index].Cells[4].Style.BackColor = Color.Red;
                                }
                                if (dy < carSetting.gSets[item].minDY || dy > carSetting.gSets[item].maxDY)
                                {
                                    dataGridViewShow.Rows[index].Cells[5].Style.BackColor = Color.Red;
                                }
                                if (dz < carSetting.gSets[item].minDZ || dz > carSetting.gSets[item].maxDZ)
                                {
                                    dataGridViewShow.Rows[index].Cells[6].Style.BackColor = Color.Red;
                                }
                            }));
                            formShow?.UpDataXYZ(new Point3D(nx, ny, nz), IOName + item);////////////////////////
                        }
                    }

                    if (checkBoxFrame.Checked)
                    {
                        FormZero form = new FormZero(true);
                        HTuple pxL = new HTuple();
                        HTuple pyL = new HTuple();
                        HTuple pzL = new HTuple();
                        foreach (var item in rbL.Keys)
                        {
                            form.dL.Add(item, null);
                            pxL.Append(rbL[item].X);
                            pyL.Append(rbL[item].Y);
                            pzL.Append(rbL[item].Z);
                        }
                        HTuple pxR = new HTuple();
                        HTuple pyR = new HTuple();
                        HTuple pzR = new HTuple();
                        foreach (var item in rbR.Keys)
                        {
                            form.dR.Add(item, null);
                            pxR.Append(rbR[item].X);
                            pyR.Append(rbR[item].Y);
                            pzR.Append(rbR[item].Z);
                        }
                        if (form.ShowDialog() == DialogResult.OK)
                        {
                            {
                                var carSetting = 车型参数[textBoxTestNum.Text].car["L"];
                                HTuple qx = new HTuple();
                                HTuple qy = new HTuple();
                                HTuple qz = new HTuple();
                                foreach (var item in form.dL.Keys)
                                {
                                    qx.Append(carSetting.gSets[item].X + form.dL[item].X);
                                    qy.Append(carSetting.gSets[item].Y + form.dL[item].Y);
                                    qz.Append(carSetting.gSets[item].Z + form.dL[item].Z);
                                }
                                if (qx.Length > 0)
                                {
                                    HHomMat3D hHomMat3D = new HHomMat3D();
                                    hHomMat3D.VectorToHomMat3d("rigid", pxL, pyL, pzL, qx, qy, qz);

                                    HTuple x = hHomMat3D.AffineTransPoint3d(pxL, pyL, pzL, out HTuple y, out HTuple z);
                                    HTuple dx = qx - x;
                                    HTuple dy = qy - y;
                                    HTuple dz = qz - z;

                                    //修改补偿
                                    var keys = rbL.Keys.ToArray();
                                    for (int i = 0; i < keys.Length; i++)
                                    {
                                        carSetting.gSets[keys[i]].offsetX = (float)dx[i].D;
                                        carSetting.gSets[keys[i]].offsetY = (float)dy[i].D;
                                        carSetting.gSets[keys[i]].offsetZ = (float)dz[i].D;
                                    }
                                    //修改坐标转换
                                    carSetting.robot2Car = hHomMat3D;
                                }

                            }
                            {

                                var carSetting = 车型参数[textBoxTestNum.Text].car["R"];
                                HTuple qx = new HTuple();
                                HTuple qy = new HTuple();
                                HTuple qz = new HTuple();
                                foreach (var item in form.dR.Keys)
                                {
                                    qx.Append(carSetting.gSets[item].X + form.dR[item].X);
                                    qy.Append(carSetting.gSets[item].Y + form.dR[item].Y);
                                    qz.Append(carSetting.gSets[item].Z + form.dR[item].Z);
                                }

                                if (qx.Length > 0)
                                {
                                    HHomMat3D hHomMat3D = new HHomMat3D();
                                    hHomMat3D.VectorToHomMat3d("rigid", pxR, pyR, pzR, qx, qy, qz);

                                    HTuple x = hHomMat3D.AffineTransPoint3d(pxR, pyR, pzR, out HTuple y, out HTuple z);
                                    HTuple dx = qx - x;
                                    HTuple dy = qy - y;
                                    HTuple dz = qz - z;

                                    //修改补偿
                                    var keys = rbR.Keys.ToArray();
                                    for (int i = 0; i < keys.Length; i++)
                                    {
                                        carSetting.gSets[keys[i]].offsetX = (float)dx[i].D;
                                        carSetting.gSets[keys[i]].offsetY = (float)dy[i].D;
                                        carSetting.gSets[keys[i]].offsetZ = (float)dz[i].D;
                                    }
                                    //修改坐标转换
                                    carSetting.robot2Car = hHomMat3D;
                                }
                            }
                            checkBoxZero.Invoke(new Action(() =>
                            {
                                checkBoxZero.Checked = false;
                                checkBoxFrame.Checked = false;
                            }));
                        }
                    }
                    if (checkBoxZero.Checked)
                    {
                        FormZero form = new FormZero(false);
                        foreach (var item in point3dL.Keys)
                        {
                            form.dL.Add(item, null);
                        }
                        foreach (var item in point3dR.Keys)
                        {
                            form.dR.Add(item, null);
                        }
                        if (form.ShowDialog() == DialogResult.OK)
                        {
                            {
                                var carSetting = 车型参数[textBoxTestNum.Text].car["L"];
                                foreach (var item in form.dL.Keys)
                                {
                                    if (carSetting.gSets.ContainsKey(item))
                                    {
                                        carSetting.gSets[item].offsetX += carSetting.gSets[item].X - point3dL[item].X + form.dL[item].X;
                                        carSetting.gSets[item].offsetY += carSetting.gSets[item].Y - point3dL[item].Y + form.dL[item].Y;
                                        carSetting.gSets[item].offsetZ += carSetting.gSets[item].Z - point3dL[item].Z + form.dL[item].Z;
                                    }
                                }
                            }
                            {
                                var carSetting = 车型参数[textBoxTestNum.Text].car["R"];
                                foreach (var item in form.dR.Keys)
                                {
                                    if (carSetting.gSets.ContainsKey(item))
                                    {
                                        carSetting.gSets[item].offsetX += carSetting.gSets[item].X - point3dR[item].X + form.dR[item].X;
                                        carSetting.gSets[item].offsetY += carSetting.gSets[item].Y - point3dR[item].Y + form.dR[item].Y;
                                        carSetting.gSets[item].offsetZ += carSetting.gSets[item].Z - point3dR[item].Z + form.dR[item].Z;
                                    }
                                }
                            }

                            checkBoxZero.Invoke(new Action(() =>
                            {
                                checkBoxZero.Checked = false;
                            }));
                        }
                    }

                    //stop = true;
                    //threadSaveImage?.Join();
                    //StopState();

                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();

            }


            ////测试温漂接口
            if (false)
            {
                String camName = "L";
                OLM oLM = new OLM();
                //机器人文件路径、机器人名（这里用L\R)、onnx模型路径
                oLM.init("./Data/config/robot", camName, "./Data/model.onnx");

                string dir1 = $"./Data/TempareCalib/{camName}/dir1";

                string dir2 = $"./Data/TempareCalib/{camName}/dir2";
                string camXYZMapPath, lightXYZMapPath, lightInCamPath, toolInCamPath;
                camXYZMapPath = $"./Data/Cam/{camName}/camImage.tiff";
                lightXYZMapPath = $"./Data/Cam/{camName}/lightImage.tiff";


                lightInCamPath = $"./Data/Cam/{camName}/LightInCam.dat";
                toolInCamPath = $"./Data/Cam/{camName}/ToolInCam.dat";


                bool rt = oLM.calib(dir1, dir2, camXYZMapPath, lightXYZMapPath, lightInCamPath, toolInCamPath);
                if (!rt)
                {
                    ShowMessage($"{Resources.LanguageDic.robot_tempareture_calib_fail}");
                }
                else
                {
                    ShowMessage($"{Resources.LanguageDic.robot_tempareture_calib_success}");

                }
                double robotXOpt, robotYOpt, robotZOpt, robotRXOpt, robotRYOpt, robotRZOpt;
                oLM.run(true, 0, 0, 0, 0, 0, 0, out robotXOpt, out robotYOpt, out robotZOpt, out robotRXOpt, out robotRYOpt, out robotRZOpt);
            }

            ///
            if (false)
            {                
                //内参文件，这里是为了对图片做矫正
                string camInterParaPath = "E:\\data\\online_det\\P07250114_calib\\R_inter_calib_20260114_file\\camparam.cal";
                //相机坐标系映射图片
                string camImageMappedPath = "E:\\code\\project\\交接项目\\炯南\\0723ZY04 汽车焊装在线尺寸检测系统的研发\\P07220073 广本一厂在线计测\\OnlineMeasurement3 - 轮廓匹配\\OnlineMeasurement\\bin\\x64\\Debug\\Data\\Cam\\R\\camImage.tiff";
                //手眼标定文件
                string ToolInCamPath = "E:\\data\\online_det\\P07250114_calib\\R_eye_in_hand_20260508\\ToolInCam.dat";
                //温漂标定数据
                string warmDir = "E:\\data\\online_det\\P07250114_calib\\Right_Low_0518";

                HCamPar camParIn = null; //相机内参
                HCamPar camParOut = null; //相机内参做了去畸变处理
                HImage mapImage; //用于畸变矫正
                mapImage = new HImage();
                HImage camImage = new HImage(camImageMappedPath);

                //内参文件读取
                HOperatorSet.ReadCamPar(camInterParaPath, out HTuple hv_CamParIn);
                HOperatorSet.ChangeRadialDistortionCamPar("adaptive", hv_CamParIn, new HTuple(0), out HTuple hv_CamParOut);
                camParIn = new HCamPar(hv_CamParIn);
                camParOut = new HCamPar(hv_CamParOut);
                mapImage.GenRadialDistortionMap(camParIn, camParOut, "bilinear");


                //手眼标定文件读取
                HPose toolInCam = null;
                HHomMat3D cam2Tool = null;
                toolInCam = new HPose();
                cam2Tool = new HHomMat3D();
                toolInCam.ReadPose(ToolInCamPath);
                cam2Tool = toolInCam.PoseInvert().PoseToHomMat3d();


                //温漂文件遍历
                string[] lightImgPaths = Directory.GetFiles(warmDir, "*_1.png");
                string[] posePaths = Directory.GetFiles(warmDir, "*_robotPose.dat");
                for (int i = 0; i < lightImgPaths.Length; i++)
                {

                    //文件打开
                    string lightImgPath = lightImgPaths[i];
                    string posePath = posePaths[i];
                    string saveCloudPath = lightImgPath.Replace(".png", ".ply");
                    HPose robotPose = new HPose();
                    HImage img = new HImage(lightImgPath);

                    robotPose.ReadPose(posePath);

                    //这里要放大1000倍,因为本来的pose是米
                    robotPose[0] = robotPose[0] * 1000;
                    robotPose[1] = robotPose[1] * 1000;
                    robotPose[2] = robotPose[2] * 1000;


                    //map转换
                    HOperatorSet.MapImage(img, mapImage, out HObject imgMapped);

                    //激光提取
                    HTuple Py, Px;
                    Px = new HTuple();
                    Py = new HTuple();

                    // 1. 阈值分割，提取灰度值 > threshold 的区域
                    HObject ho_Region;
                    HOperatorSet.Threshold(imgMapped, out ho_Region, 200, 255);

                    // 2. 获取区域中所有点的坐标 (Row, Column)
                    HTuple hv_Rows, hv_Columns;
                    HOperatorSet.GetRegionPoints(ho_Region, out hv_Rows, out hv_Columns);

                    // 3. 赋值给 px (列/X) 和 py (行/Y)
                    Px = hv_Columns;
                    Py = hv_Rows;

                    ////转相机坐标
                    HTuple camX, camY, camZ;

                    // 分离三个通道
                    HObject ho_ChX, ho_ChY, ho_ChZ;
                    HOperatorSet.AccessChannel(camImage, out ho_ChX, 1);
                    HOperatorSet.AccessChannel(camImage, out ho_ChY, 2);
                    HOperatorSet.AccessChannel(camImage, out ho_ChZ, 3);

                    // 获取指定坐标处的灰度值（即XYZ值）

                    HOperatorSet.GetGrayval(ho_ChX, Py, Px, out camX);
                    HOperatorSet.GetGrayval(ho_ChY, Py, Px, out camY);
                    HOperatorSet.GetGrayval(ho_ChZ, Py, Px, out camZ);


                    //相机转工具坐标系
                    HTuple toolX = cam2Tool.AffineTransPoint3d(camX, camY, camZ, out HTuple toolY, out HTuple toolZ);

                    // 转为mm为单位
                    HTuple toolX_mm = toolX * 1000;
                    HTuple toolY_mm = toolY * 1000;
                    HTuple toolZ_mm = toolZ * 1000;


                    //工具转基座标
                    HHomMat3D 工具转基座标 = robotPose.PoseToHomMat3d();
                    HTuple rbX = 工具转基座标.AffineTransPoint3d(toolX_mm, toolY_mm, toolZ_mm, out HTuple rbY, out HTuple rbZ);

                    SaveAsPly(rbX, rbY, rbZ, saveCloudPath);
                }


            }


        }

        private void 仿真计算(string IOName, string[] Lfiles, Dictionary<int, Point3D> point3d, Dictionary<int, Point3D> point3dBase, Dictionary<int, Point3D> rb)
        {

            Dictionary<int, Point3D> point3dRobot = new Dictionary<int, Point3D>();
            Dictionary<int, Point3D> point3dCam = new Dictionary<int, Point3D>();
            Dictionary<int, Point3D> point3dModel = new Dictionary<int, Point3D>();


            var camSetting = 相机参数[IOName];
            if (!车型参数[textBoxTestNum.Text].car.ContainsKey(IOName))
            {
                ShowMessage($"{IOName}{Resources.LanguageDic.para_has_not_made}", Color.Red);
                return;
            }
            var carSetting = 车型参数[textBoxTestNum.Text].car[IOName];
            int pictureBoxIndex = 0;
            foreach (var file1 in Lfiles)
            {
                pictureBoxIndex++;
                var s = Path.GetFileNameWithoutExtension(file1).Split('_');
                int pointNum = int.Parse(s[1]);
                try
                {
                    string file0 = file1.Replace("_1.png", "_0.png");

                    //采图，计算
                    HImage hImage2D = null;
                    HImage hImageLight = null;
                    HImage hImage2D匹配图 = null;
                    HImage hImageLight匹配图 = null;
                    float Px0 = 0, Py0 = 0, Px1 = 0, Py1 = 0, Px2 = 0, Py2 = 0;

                    bool led匹配 = false;
                    bool light匹配1 = false;
                    bool light匹配2 = false;

                    Thread.Sleep(300);
                    formShow?.UpData灯(IOName, true);///////////////////////////////////

                    //检测定位

                    if (carSetting == null || !carSetting.gSets.ContainsKey(pointNum))//该车型或该测点未做参数,只拍照显示
                    {
                        ShowMessage($"{IOName}_{pointNum} {Resources.LanguageDic.para_has_not_made}", Color.Red);

                        //激光图
                        Thread.Sleep(20);
                        if (File.Exists(file1))
                        {
                            hImageLight = new HImage(file1);
                        }
                        if (hImageLight != null)
                        {
                            formShow?.UpDataCamImage(hImageLight, IOName + pictureBoxIndex);//////////////////////////
                        }
                        else
                        {
                            ShowMessage(IOName + $"{Resources.LanguageDic.cam1_fail}", Color.Red);
                        }

                        //平面图             
                        Thread.Sleep(20);
                        if (File.Exists(file0))
                        {
                            hImage2D = new HImage(file0);
                        }
                        if (hImage2D != null)
                        {
                            formShow?.UpDataCamImage(hImage2D, IOName + pictureBoxIndex);//////////////////////////
                        }
                        else
                        {
                            ShowMessage(IOName + $"{Resources.LanguageDic.cam0_fail}", Color.Red);
                        }
                    }
                    else//该车型已做参数
                    {

                        if (carSetting.gSets[pointNum].type != "棱" && carSetting.gSets[pointNum].type != "槽")//不是棱、不是槽不可以跳过
                        {
                            //平面图             
                            Thread.Sleep(100);
                            if (File.Exists(file0))
                            {
                                hImage2D = new HImage(file0);
                            }
                            if (hImage2D != null)
                            {
                                //formShow?.UpDataCamImage(hImage2D, IOName + pictureBoxIndex);//////////////////////////

                                try
                                {
                                    //匹配计算
                                    if (camSetting != null)
                                    {
                                        //临时屏蔽

                                        HImage map = hImage2D.MapImage(camSetting.mapImage);
                                        //HImage map = hImage2D.Clone();

                                        if (carSetting.rectangle0.ContainsKey(pointNum) && carSetting.ShapeModels0.ContainsKey(pointNum))
                                        {
                                            if (carSetting.FindPxPy(map, carSetting.rectangle0[pointNum], carSetting.ShapeModels0[pointNum], carSetting.gSets[pointNum].score0, carSetting.modeCenter0[pointNum].X, carSetting.modeCenter0[pointNum].Y, ref Px0, ref Py0, out double dx, out double dy))
                                            {
                                                led匹配 = true;
                                                ShowMessage($"{IOName}_{pointNum}_0 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                            }
                                            else
                                            {
                                                ShowMessage($"{IOName}_{pointNum}_0 {Resources.LanguageDic.Match_fail}", Color.Red);
                                            }
                                            hImage2D匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle0[pointNum], carSetting.modeCenter0[pointNum].X, carSetting.modeCenter0[pointNum].Y, Px0, Py0, carSetting.ShapeModels0[pointNum]);
                                            formShow?.UpDataCamImage(hImage2D匹配图, IOName + pictureBoxIndex);/////////////////////////
                                        }
                                        else if (carSetting.rectangle0.ContainsKey(pointNum) && carSetting.Models0.ContainsKey(pointNum))
                                        {
                                            if (carSetting.FindPxPy(map, carSetting.rectangle0[pointNum], carSetting.Models0[pointNum], carSetting.gSets[pointNum].score0, carSetting.modeCenter0[pointNum].X, carSetting.modeCenter0[pointNum].Y, ref Px0, ref Py0, out double dx, out double dy))
                                            {
                                                led匹配 = true;
                                                ShowMessage($"{IOName}_{pointNum}_0 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                            }
                                            else
                                            {
                                                ShowMessage($"{IOName}_{pointNum}_0 {Resources.LanguageDic.Match_fail}", Color.Red);
                                            }
                                            hImage2D匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle0[pointNum], carSetting.modeCenter0[pointNum].X, carSetting.modeCenter0[pointNum].Y, Px0, Py0);
                                            formShow?.UpDataCamImage(hImage2D匹配图, IOName + pictureBoxIndex);/////////////////////////
                                        }
                                        else
                                        {
                                            ShowMessage($"{IOName}_{pointNum}_0 {Resources.LanguageDic.para_has_not_made}", Color.Red);
                                        }
                                    }
                                    else
                                    {
                                        ShowMessage($"{IOName} {Resources.LanguageDic.no_cam_calib}", Color.Red);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    ShowMessage($"{IOName}_{pointNum}_0 {Resources.LanguageDic.match_error}:{ex}", Color.Red);
                                }
                            }
                            else
                            {
                                ShowMessage(IOName + $"{Resources.LanguageDic.cam0_fail}", Color.Red);
                            }
                        }

                        //激光图
                        Thread.Sleep(20);
                        if (File.Exists(file1))
                        {
                            hImageLight = new HImage(file1);
                        }
                        if (hImageLight != null)
                        {

                            try
                            {
                                //匹配计算
                                if (camSetting != null)
                                {
                                    int flag = 0;
                                    //临时屏蔽

                                    HImage map = hImageLight.MapImage(camSetting.mapImage);

                                    if (carSetting.gSets[pointNum].locationLightMode == 0) 
                                    {
                                        //HImage map = hImageLight.Clone();
                                        if (carSetting.rectangle1.ContainsKey(pointNum) && carSetting.Models1.ContainsKey(pointNum))
                                        {
                                            if (carSetting.FindPxPy(map, carSetting.rectangle1[pointNum], carSetting.Models1[pointNum], carSetting.gSets[pointNum].score1, carSetting.modeCenter1[pointNum].X, carSetting.modeCenter1[pointNum].Y, ref Px1, ref Py1, out double dx, out double dy))
                                            {
                                                light匹配1 = true;
                                                ShowMessage($"{IOName}_{pointNum}_1 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                            }
                                            else
                                            {
                                                ShowMessage($"{IOName}_{pointNum}_1 {Resources.LanguageDic.Match_fail}", Color.Red);
                                            }
                                            flag += 1;
                                        }
                                        else
                                        {
                                            ShowMessage($"{IOName}_{pointNum}_1 {Resources.LanguageDic.no_model}", Color.Red);
                                        }

                                        if (carSetting.gSets[pointNum].type != "棱")//不是棱不可跳过
                                        {
                                            if (carSetting.rectangle2.ContainsKey(pointNum) && carSetting.Models2.ContainsKey(pointNum))
                                            {
                                                if (carSetting.FindPxPy(map, carSetting.rectangle2[pointNum], carSetting.Models2[pointNum], carSetting.gSets[pointNum].score2, carSetting.modeCenter2[pointNum].X, carSetting.modeCenter2[pointNum].Y, ref Px2, ref Py2, out double dx, out double dy))
                                                {
                                                    light匹配2 = true;
                                                    ShowMessage($"{IOName}_{pointNum}_2 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                                }
                                                else
                                                {
                                                    ShowMessage($"{IOName}_{pointNum}_2 {Resources.LanguageDic.Match_fail}", Color.Red);
                                                }
                                                flag += 2;
                                            }
                                            else
                                            {
                                                ShowMessage($"{IOName}_{pointNum}_2 {Resources.LanguageDic.no_model}", Color.Red);
                                            }
                                        }
                                    }
                                    else
                                    {
                                        if (led匹配)
                                        {
                                            if (carSetting.rectangle1.ContainsKey(pointNum))
                                            {

                                                if (carSetting.FindPxPy(map, carSetting.rectangle1[pointNum], -carSetting.gSets[pointNum].distanceThre, carSetting.gSets[pointNum].score1,
                                                    carSetting.modeCenter1[pointNum].X, carSetting.modeCenter1[pointNum].Y, Px0, ref Px1, ref Py1, out double dx, out double dy))
                                                {
                                                    light匹配1 = true;
                                                    ShowMessage($"{IOName}_{pointNum}_1 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                                }
                                                else
                                                {
                                                    ShowMessage($"{IOName}_{pointNum}_1 {Resources.LanguageDic.Match_fail}", Color.Red);
                                                }
                                                flag += 1;
                                            }
                                            if (carSetting.gSets[pointNum].type != "棱")//不是棱不可跳过
                                            {
                                                if (carSetting.rectangle2.ContainsKey(pointNum))
                                                {
                                                    if (carSetting.FindPxPy(map, carSetting.rectangle2[pointNum], carSetting.gSets[pointNum].distanceThre, carSetting.gSets[pointNum].score2,
                                                        carSetting.modeCenter2[pointNum].X, carSetting.modeCenter2[pointNum].Y, Px0, ref Px2, ref Py2, out double dx, out double dy))
                                                    {
                                                        light匹配2 = true;
                                                        ShowMessage($"{IOName}_{pointNum}_2 dx = {dx:0.000}{Resources.LanguageDic.pix}, dy = {dy:0.000}{Resources.LanguageDic.pix}");
                                                    }
                                                    else
                                                    {
                                                        ShowMessage($"{IOName}_{pointNum}_2 {Resources.LanguageDic.Match_fail}", Color.Red);
                                                    }
                                                    flag += 2;
                                                }
                                                else
                                                {
                                                    ShowMessage($"{IOName}_{pointNum}_2 {Resources.LanguageDic.no_model}", Color.Yellow);
                                                }
                                            }


                                        }

                                    }


                                    if (flag == 1)
                                    {
                                        hImageLight匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle1[pointNum], carSetting.modeCenter1[pointNum].X, carSetting.modeCenter1[pointNum].Y, Px1, Py1);
                                    }
                                    else if (flag == 2)
                                    {
                                        hImageLight匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle2[pointNum], carSetting.modeCenter2[pointNum].X, carSetting.modeCenter2[pointNum].Y, Px2, Py2);
                                    }
                                    else if (flag == 3)
                                    {
                                        hImageLight匹配图 = carSetting.GetShowHIamge(map, carSetting.rectangle1[pointNum], carSetting.modeCenter1[pointNum].X, carSetting.modeCenter1[pointNum].Y, Px1, Py1, carSetting.rectangle2[pointNum], carSetting.modeCenter2[pointNum].X, carSetting.modeCenter2[pointNum].Y, Px2, Py2);
                                    }

                                    if (hImageLight匹配图 != null)
                                    {
                                        formShow?.UpDataCamImage(hImageLight匹配图, IOName + pictureBoxIndex);/////////////////////////
                                    }
                                }
                                else
                                {
                                    ShowMessage($"{IOName} {Resources.LanguageDic.no_cam_calib}", Color.Red);
                                }
                            }
                            catch (Exception ex)
                            {
                                ShowMessage($"{IOName}_{pointNum}_1 {Resources.LanguageDic.match_error}:{ex.Message}", Color.Red);
                            }
                        }
                        else
                        {
                            ShowMessage(IOName + $"{Resources.LanguageDic.cam1_fail}", Color.Red);
                        }

                        //图片显示
                        if (hImageLight != null)
                        {
                            formShow?.UpDataCamImage(hImageLight, IOName + pictureBoxIndex);//////////////////////////
                        }
                        if (hImage2D != null)
                        {
                            formShow?.UpDataCamImage(hImage2D, IOName + pictureBoxIndex);//////////////////////////
                        }


                        }

                    //坐标转换
                    Dictionary<string, string> 测点数据表 = new Dictionary<string, string>();

                    double X = 0, Y = 0, Z = 0;
                    bool b有数据 = false;
                    bool 检测异常 = true;

                    ShowMessage(IOName + $"Start runMatch");

                    HPose Pose = new HPose(carSetting.gSets[pointNum].pX, carSetting.gSets[pointNum].pY, carSetting.gSets[pointNum].pZ,
                                carSetting.gSets[pointNum].pRX, carSetting.gSets[pointNum].pRY, carSetting.gSets[pointNum].pRZ, "Rp+T", "abg", "point");

                    ShowMessage(IOName + $"Robot Pose:(x:{Pose[0].D},y:{Pose[1].D},z:{Pose[2].D},rx:{Pose[3].D},ry:{Pose[4].D},rz:{Pose[5].D})");


                    runMatch(camSetting, carSetting, IOName,ref point3dCam, ref point3dRobot, ref point3dModel,ref point3dBase, ref 检测异常, pointNum, Pose, Px0, Py0, Px1, Py1, Px2, Py2, led匹配, light匹配1, light匹配2, ref X, ref Y, ref Z, 测点数据表, ref b有数据);

                    //结果显示

                    if (b有数据)
                    {
                        point3d.Add(pointNum, new Point3D(X, Y, Z));

                        rb.Add(pointNum, new Point3D(point3dRobot[pointNum].X, point3dRobot[pointNum].Y, point3dRobot[pointNum].Z));

                        double dx = X - carSetting.gSets[pointNum].X;
                        double dy = Y - carSetting.gSets[pointNum].Y;
                        double dz = Z - carSetting.gSets[pointNum].Z;
                        double dd = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        ShowMessage($"{IOName}_{pointNum} dx = {dx:0.000}mm, dy = {dy:0.000}mm, dz = {dz:0.000}mm, dd = {dd:0.000}mm");

                        dataGridViewShow.BeginInvoke(new Action(() =>
                        {
                            int index = dataGridViewShow.Rows.Add(IOName + pointNum, X.ToString("0.000"), Y.ToString("0.000"), Z.ToString("0.000"), dx.ToString("0.000"), dy.ToString("0.000"), dz.ToString("0.000"), dd.ToString("0.000"));
                            if (dx < carSetting.gSets[pointNum].minDX || dx > carSetting.gSets[pointNum].maxDX)
                            {
                                dataGridViewShow.Rows[index].Cells[4].Style.BackColor = Color.Red;
                            }
                            if (dy < carSetting.gSets[pointNum].minDY || dy > carSetting.gSets[pointNum].maxDY)
                            {
                                dataGridViewShow.Rows[index].Cells[5].Style.BackColor = Color.Red;
                            }
                            if (dz < carSetting.gSets[pointNum].minDZ || dz > carSetting.gSets[pointNum].maxDZ)
                            {
                                dataGridViewShow.Rows[index].Cells[6].Style.BackColor = Color.Red;
                            }
                        }));

                        formShow?.UpDataXYZ(point3d[pointNum], IOName + pointNum);////////////////////////
                    }

                    formShow?.UpData灯(IOName, false);/////////////////////////////////

                    try
                    {
                        //存图
                        ShowMessage($"{IOName}_{pointNum:00} {Resources.LanguageDic.start_img}");
                        hImage2D匹配图?.WriteImage("jpeg 80", 0, $"{Path.GetDirectoryName(file1)}\\{IOName}_{pointNum:00}_0p.jpg");
                        hImageLight匹配图?.WriteImage("jpeg 80", 0, $"{Path.GetDirectoryName(file0)}\\{IOName}_{pointNum:00}_1p.jpg");
                        ShowMessage($"{IOName}_{pointNum:00} {Resources.LanguageDic.save_img_finish}");
                    }
                    catch (Exception ex)
                    {
                        ShowMessage($"{IOName}_{pointNum} {Resources.LanguageDic.save_img_error}：{ex}", Color.Red);
                    }

                }
                catch (Exception ex)
                {
                    ShowMessage($"{IOName}_{pointNum} {Resources.LanguageDic.cam_error}:{ex}", Color.Red);
                }
            }

            // 临时保存
            string filePath = $"{IOName}_point3dRobot.ply";
            SavePly(point3dRobot, filePath);
            filePath = $"{IOName}_point3dModel.ply";
            SavePly(point3dModel, filePath);

            //获取拍照姿态位姿并保存点云数据
            filePath = $"{IOName}_camPose.ply";
            HPose[] poses = new HPose[Lfiles.Length];
            int poseID = 0;
            foreach (var file1 in Lfiles)
            {
                var s = Path.GetFileNameWithoutExtension(file1).Split('_');
                int pointNum = int.Parse(s[1]);
                if (carSetting != null && carSetting.gSets.ContainsKey(pointNum))
                {
                    HTuple pose = new HTuple();
                    HOperatorSet.CreatePose(carSetting.gSets[pointNum].pX, carSetting.gSets[pointNum].pY, carSetting.gSets[pointNum].pZ,
                        carSetting.gSets[pointNum].pRX, carSetting.gSets[pointNum].pRY, carSetting.gSets[pointNum].pRZ,
                         "Rp+T", "abg", "point", out pose);
                    poses[poseID] = new HPose(pose);
                    poseID++;
                } 
            }
            Tool.WriteMultiplePoseAxes(poses, filePath);


            try
            {
                //重新计算手眼标定和数模的映射矩阵
                //先转回m单位
                for (int i = 0; i < poses.Length; i++)
                {
                    poses[i][0] /= 1000;
                    poses[i][1] /= 1000;
                    poses[i][2] /= 1000;

                }
                foreach (var item in point3dModel)
                {
                    point3dModel[item.Key].X /= 1000;
                    point3dModel[item.Key].Y /= 1000;
                    point3dModel[item.Key].Z /= 1000;
                }
                foreach (var item in point3dRobot)
                {
                    point3dRobot[item.Key].X /= 1000;
                    point3dRobot[item.Key].Y /= 1000;
                    point3dRobot[item.Key].Z /= 1000;
                }

                // 用有问题的手眼标定数据来算
                #region

                //HandEyeCalibrator.CalibrationResult rt = HandEyeCalibrator.Solve( point3dRobot.Values.ToArray(), point3dBase.Values.ToArray(), poses, camSetting.cam2Tool);

                ////算出新的目标点位，并保存
                //Point3D[] correctBasePoint =  HandEyeCalibrator.CorrectBasePoints(point3dRobot.Values.ToArray(), poses,camSetting.cam2Tool,rt);

                //Dictionary<int, Point3D> point3dRobotNew = new Dictionary<int, Point3D>();

                //// 保存点云,转为mm
                //int pointID = 0;
                //foreach (var item in point3dRobot)
                //{
                //    point3dRobotNew.Add(item.Key, correctBasePoint[pointID]);
                //    pointID++;
                //}
                //foreach (var item in point3dRobotNew)
                //{
                //    point3dRobotNew[item.Key].X *= 1000;
                //    point3dRobotNew[item.Key].Y *= 1000;
                //    point3dRobotNew[item.Key].Z *= 1000;
                //}
                //filePath = $"{IOName}_point3dRobotNew.ply";
                //SavePly(point3dRobotNew, filePath);
                #endregion


                // 直接用相机坐标系的点来做手眼
                #region
                HandEyeCalibrator.CalibrationResult rt = HandEyeCalibrator.SolveFromCamera(point3dCam.Values.ToArray(), point3dModel.Values.ToArray(), poses);
                Point3D[] correctBasePoint = HandEyeCalibrator.CamToBase(point3dCam.Values.ToArray(), poses, rt.Cam2ToolMatrix);
                Dictionary<int, Point3D> point3dRobotNew = new Dictionary<int, Point3D>();

                // 保存点云,转为mm
                int pointID = 0;
                foreach (var item in point3dRobot)
                {
                    point3dRobotNew.Add(item.Key, correctBasePoint[pointID]);
                    pointID++;
                }
                foreach (var item in point3dRobotNew)
                {
                    point3dRobotNew[item.Key].X *= 1000;
                    point3dRobotNew[item.Key].Y *= 1000;
                    point3dRobotNew[item.Key].Z *= 1000;
                }
                filePath = $"{IOName}_point3dRobotNew.ply";
                SavePly(point3dRobotNew, filePath);
                //打印手眼标定矩阵
                ShowMessage($"{IOName} old cam2Tool [{camSetting.cam2Tool[0].D},{camSetting.cam2Tool[1].D},{camSetting.cam2Tool[2].D},{camSetting.cam2Tool[3].D}," +
                    $"{camSetting.cam2Tool[4].D},{camSetting.cam2Tool[5].D},{camSetting.cam2Tool[6].D},{camSetting.cam2Tool[7].D}," +
                    $"{camSetting.cam2Tool[8].D},{camSetting.cam2Tool[9].D},{camSetting.cam2Tool[10].D},{camSetting.cam2Tool[11].D}] ");

                ShowMessage($"{IOName} new cam2Tool [{rt.Cam2ToolMatrix[0, 0]},{rt.Cam2ToolMatrix[0, 1]},{rt.Cam2ToolMatrix[0, 2]},{rt.Cam2ToolMatrix[0, 3]}," +
                    $"{rt.Cam2ToolMatrix[1, 0]},{rt.Cam2ToolMatrix[1, 1]},{rt.Cam2ToolMatrix[1, 2]},{rt.Cam2ToolMatrix[1, 3]}," +
                    $"{rt.Cam2ToolMatrix[2, 0]},{rt.Cam2ToolMatrix[2, 1]},{rt.Cam2ToolMatrix[2, 2]},{rt.Cam2ToolMatrix[2, 3]}] ");


                //看一下直接用，有没有问题
                HHomMat3D cam2Tool = new HHomMat3D();
                cam2Tool[0] = rt.Cam2ToolMatrix[0, 0];
                cam2Tool[1] = rt.Cam2ToolMatrix[0, 1];
                cam2Tool[2] = rt.Cam2ToolMatrix[0, 2];
                cam2Tool[3] = rt.Cam2ToolMatrix[0, 3];
                cam2Tool[4] = rt.Cam2ToolMatrix[1, 0];
                cam2Tool[5] = rt.Cam2ToolMatrix[1, 1];
                cam2Tool[6] = rt.Cam2ToolMatrix[1, 2];
                cam2Tool[7] = rt.Cam2ToolMatrix[1, 3];
                cam2Tool[8] = rt.Cam2ToolMatrix[2, 0];
                cam2Tool[9] = rt.Cam2ToolMatrix[2, 1];
                cam2Tool[10] = rt.Cam2ToolMatrix[2, 2];
                cam2Tool[11] = rt.Cam2ToolMatrix[2, 3];

                HPose toolInCam = cam2Tool.HomMat3dInvert().HomMat3dToPose();

                toolInCam = toolInCam.ConvertPoseType("Rp+T", "abg", "point");
                filePath = $"{IOName}_ToolInCam.dat";
                HOperatorSet.WritePose(toolInCam, filePath);

                #endregion
            }
            catch (Exception )
            { 
            }
           
        }

        private static void SavePly(Dictionary<int, Point3D> point3dRobot, string filePath)
        {
            if (point3dRobot.Count == 0)
            {
                return;
            }
            //临时保存点云
            HTuple hv_X = new HTuple();
            HTuple hv_Y = new HTuple();
            HTuple hv_Z = new HTuple();
            // 先收集到数组，一次性构造 HTuple，避免逐条 Append 的性能问题
            double[] xArr = new double[point3dRobot.Count];
            double[] yArr = new double[point3dRobot.Count];
            double[] zArr = new double[point3dRobot.Count];
            int iter = 0;
            foreach (var item in point3dRobot)
            {
                xArr[iter] = item.Value.X;
                yArr[iter] = item.Value.Y;
                zArr[iter] = item.Value.Z;
                iter++;
                //if (iter >= 10)
                //{
                //    break;
                //}
            }
            hv_X = new HTuple(xArr);
            hv_Y = new HTuple(yArr);
            hv_Z = new HTuple(zArr);

            // ---- Step 2: 创建 3D 对象模型 ----
            HTuple hv_OM3D;
            // Halcon 21.05+ 提供此算子，直接从点坐标创建对象模型
            HOperatorSet.GenObjectModel3dFromPoints(hv_X, hv_Y, hv_Z, out hv_OM3D);

            // ---- Step 3: 写出 PLY 文件 ----
            HOperatorSet.WriteObjectModel3d(
                hv_OM3D,
                "ply",              // 文件格式
                filePath,           // 输出路径，如 @"D:\output.ply"
                new HTuple(),       // GenParamName  (无额外参数)
                new HTuple()        // GenParamValue
            );

            // ---- Step 4: 释放资源 ----
            HOperatorSet.ClearObjectModel3d(hv_OM3D);
        }
       
        
        #endregion

        #region 光源激光控制
        private void checkBoxLedL_CheckedChanged(object sender, EventArgs e)
        {
            if (checkBoxLedL.Checked)
            {
                checkBoxLedL.BackColor = Color.Green;
                try
                {
                    if (相机["L"].IsOpen)
                    {
                        相机["L"].SetLine2Inverter(true);
                    }
                }
                catch (Exception ex)
                {
                    ShowMessage($"{Resources.LanguageDic.Serial_port_sending_exception}：" + ex.Message, Color.Red);
                }
            }
            else
            {
                checkBoxLedL.BackColor = 原色;
                try
                {
                    if (相机["L"].IsOpen)
                    {
                        相机["L"].SetLine2Inverter(false);
                    }
                }
                catch (Exception ex)
                {
                    ShowMessage($"{Resources.LanguageDic.Serial_port_sending_exception}：" + ex.Message, Color.Red);
                }
            }
        }

        private void checkBoxLightL_CheckedChanged(object sender, EventArgs e)
        {
            if (checkBoxLightL.Checked)
            {
                checkBoxLightL.BackColor = Color.Green;
                try
                {
                    if (相机["L"].IsOpen)
                    {
                        相机["L"].SetLine1Inverter(true);
                    }
                }
                catch (Exception ex)
                {
                    ShowMessage($"{Resources.LanguageDic.Serial_port_sending_exception} ：" + ex.Message, Color.Red);
                }
            }
            else
            {
                checkBoxLightL.BackColor = 原色;
                try
                {
                    if (相机["L"].IsOpen)
                    {
                        相机["L"].SetLine1Inverter(false);
                    }
                }
                catch (Exception ex)
                {
                    ShowMessage($"{Resources.LanguageDic.Serial_port_sending_exception}：" + ex.Message, Color.Red);
                }
            }
        }

        private void checkBoxLedR_CheckedChanged(object sender, EventArgs e)
        {
            if (checkBoxLedR.Checked)
            {
                checkBoxLedR.BackColor = Color.Green;
                try
                {
                    if (!sp.IsOpen)
                    {
                        sp.Open();
                    }
                    sp.WriteLine("SD1000#");
                }
                catch (Exception ex)
                {
                    ShowMessage($"{Resources.LanguageDic.Serial_port_sending_exception} ：" + ex.Message, Color.Red);
                }
            }
            else
            {
                checkBoxLedR.BackColor = 原色;
                try
                {
                    if (!sp.IsOpen)
                    {
                        sp.Open();
                    }
                    sp.WriteLine("SD0000#");
                }
                catch (Exception ex)
                {
                    ShowMessage($"{Resources.LanguageDic.Serial_port_sending_exception} ：" + ex.Message, Color.Red);
                }
            }
        }

        private void checkBoxLightR_CheckedChanged(object sender, EventArgs e)
        {
            if (checkBoxLightR.Checked)
            {
                checkBoxLightR.BackColor = Color.Green;
                try
                {
                    if (!sp.IsOpen)
                    {
                        sp.Open();
                    }
                    sp.WriteLine("SC1000#");
                }
                catch (Exception ex)
                {
                    ShowMessage($"{Resources.LanguageDic.Serial_port_sending_exception} ：" + ex.Message, Color.Red);
                }
            }
            else
            {
                checkBoxLightR.BackColor = 原色;
                try
                {
                    if (!sp.IsOpen)
                    {
                        sp.Open();
                    }
                    sp.WriteLine("SC0000#");
                }
                catch (Exception ex)
                {
                    ShowMessage($"{Resources.LanguageDic.Serial_port_sending_exception} ：" + ex.Message, Color.Red);
                }
            }
        }
        #endregion

        private void buttonSetting_Click(object sender, EventArgs e)
        {
            var form = new FormSet();
            form.ShowDialog();
            if (form.IsSave)
            {
                buttonClear.Enabled = true;
            }
        }
        bool loadAgain = false;
        private void buttonClear_Click(object sender, EventArgs e)
        {
            loadAgain = true;
            buttonClear.Enabled = false;
        }
        private void buttonSave_Click(object sender, EventArgs e)
        {
            bool b = true;
            foreach (var item in 车型参数.Values)
            {
                if (!item.Save())
                {
                    b = false;
                    MessageBox.Show(item.CarName + $"{Resources.LanguageDic.save_fail}！");
                }
            }
            if (b)
            {
                MessageBox.Show($"{Resources.LanguageDic.save_success}！");
            }
        }
        bool bSkipStart = false;
        private void buttonSkipStart_Click(object sender, EventArgs e)
        {
            if (!bSkipStart)
            {
                if (DialogResult.OK == MessageBox.Show($"{Resources.LanguageDic.sure_skip_start_signal}？", $"{Resources.LanguageDic.tip}", MessageBoxButtons.OKCancel))
                {
                    bSkipStart = true;
                }
            }
        }

        private void FormRun_Paint(object sender, PaintEventArgs e)
        {
            Control control = (Control)sender;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;//抗锯齿

            GraphicsPath graphicsPath = new GraphicsPath();
            if (control.ClientRectangle.Width > 0 && control.ClientRectangle.Height > 0)
            {
                graphicsPath.AddRectangle(control.ClientRectangle);
                LinearGradientBrush brush = new LinearGradientBrush(control.ClientRectangle, Color.FromArgb(100, 212, 225), Color.FromArgb(100, 162, 225), LinearGradientMode.BackwardDiagonal);
                g.FillPath(brush, graphicsPath);
            }
        }

        private void comboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {
            //切换语言id
            GlobalVarAndFunc.LANGUAGE_ID = comboBox1.SelectedIndex;
            // 初始化界面
            GeneralFunc.ChangeLanguateFun(typeof(FormRun), this);
            if (GlobalVarAndFunc.SHOW_MESSAGE)
            {
                // 弹窗显示
                MessageBox.Show(Resources.LanguageDic.change_language_success);

            }
            //记录语言id
            GlobalVarAndFunc.WriteLanguageID();

            //从新打开formshow

            if (formShow != null && formShow.IsShow)
            {
                formShow.EnableClose = true;
                formShow.Invoke(new Action(() =>
                {
                    formShow.Close();
                }));
            }

            formShow = new FormShow();

#if GW
            formShow.Text = Resources.LanguageDic.Online_Det;
#else
            formShow.Text = "白车身后围在线测量系统";
#endif

            Thread thread = new Thread(() =>
            {
                formShow.ShowDialog();
            });
            thread.Start();
            while (!formShow.IsShow) Thread.Sleep(10);
            formShow.BeginInvoke(new Action(() =>
            {
                int index = 0;
                for (int i = 1; i < Screen.AllScreens.Length; i++)
                {
                    if (Screen.AllScreens[i].Bounds.Width >= Screen.AllScreens[i - 1].Bounds.Width)
                    {
                        index = i;
                    }
                }
                formShow.SetFormWindowState(FormWindowState.Normal);
                formShow.Left = Screen.AllScreens[index].Bounds.Left;
                formShow.Top = Screen.AllScreens[index].Bounds.Top;
                formShow.SetFormWindowState(FormWindowState.Maximized);
            }));
        }

        private void button1_Click(object sender, EventArgs e)
        {

            相机.Clear();
            相机参数.Clear();
            string[] camPaths = Directory.GetDirectories("Data\\Cam");
            foreach (var item in camPaths)
            {
                string name = Path.GetFileNameWithoutExtension(item);

                相机.Add(name, new BaslerCamera.Cam());

                CamSetting camSetting = new CamSetting(name);
                if (camSetting.Load(item))
                {
                    相机参数.Add(name, camSetting);
                    ShowMessage($"{name}{Resources.LanguageDic.cam}{Resources.LanguageDic.para_load_success}");
                }
                else
                {
                    ShowMessage($"{name}{Resources.LanguageDic.cam}{Resources.LanguageDic.para_load_fail}", Color.Red);
                }
            }
            foreach (var item in 相机.Keys)
            {
                if (相机[item].OpenByName(item))
                {
                    ShowMessage(item + $"{Resources.LanguageDic.cam_open_success}");
                }
                else
                {
                    ShowMessage(item + $"{Resources.LanguageDic.cam_open_fail}", Color.Red);
                    return;
                }
            }
        }

        private void button2_Click(object sender, EventArgs e)
        {
            if (相机["L"].IsOpen)
            {
                相机["L"].OneShot(out HImage img);

                formShow?.UpDataCamImage(img, "L1");

            }
        }

        private void button_setPLC_Click(object sender, EventArgs e)
        {
            //如果打开了，要先关闭
            plcClose();
            plc.ShowForm();
            //重新初始化
            plcInit();
        }

        private void button3_Click(object sender, EventArgs e)
        {

            string address = camIODict["L"]["Result"].Address.Split('.')[0] + "." + (int.Parse(camIODict["L"]["Result"].Address.Split('.')[1]) + 1).ToString();

            //var writeYRef = plc.Write("D1410", (int)(99999 * 100));

            //// 测试机器人信息解析
            //IRobot robot;
            ////默认库卡
            //robot = new KukaRobot();
            //switch (robot_Type)
            //{
            //    case Robot_Type.Kuka:
            //        robot = new KukaRobot();
            //        break;

            //    case Robot_Type.Kawasaki:
            //        robot = new KawasakiRobot();
            //        break;
            //}
            //robot.robotName = "L";
            //robot.Load();

            //((KukaRobot)robot).FormatTransformPose("{E6POS: X 1052.40222, Y 10.9672298, Z 34.9790077, A 89.9990, B 1.79503317E-07, C -175.499, S 2, T 11, E1 0.0, E2 0.0, E3 0.0, E4 0.0, E5 0.0, E6 0.0}",out HPose pose);
            //((KukaRobot)robot).FormatTransformAXIS("{E6POS: A1 1052.40222, A2 10.9672298, A3 34.9790077, A4 89.9990, A5 1.79503317E-07, A6 -175.499, S 2, T 11, E1 0.0, E2 0.0, E3 0.0, E4 0.0, E5 0.0, E6 0.0}", out HTuple angle);
        }

        private void button_setRobotL_Click(object sender, EventArgs e)
        {
            //机器人
            IRobot robot;
            //默认库卡
            robot = new KukaRobot();
            switch (robot_Type)
            {
                case Robot_Type.Kuka:
                    robot = new KukaRobot();
                    robot.robotName = "L";
                    ((KukaRobot)robot).ShowForm();
                    break;

                case Robot_Type.Kawasaki:
                    robot = new KawasakiRobot();
                    robot.robotName = "L";
                    ((KawasakiRobot)robot).ShowForm();
                    break;
            }

            

        }

        private void button_setRobotR_Click(object sender, EventArgs e)
        {
            //机器人
            IRobot robot;
            //默认库卡
            robot = new KukaRobot();
            switch (robot_Type)
            {
                case Robot_Type.Kuka:
                    robot = new KukaRobot();
                    robot.robotName = "R";
                    ((KukaRobot)robot).ShowForm();
                    break;  

                case Robot_Type.Kawasaki:
                    robot = new KawasakiRobot();
                    robot.robotName = "R";
                    ((KawasakiRobot)robot).ShowForm();
                    break;
            }
           
        }

        private void FormRun_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.P)
            {
                //e.Handled = true;
                //e.SuppressKeyPress = true; // 阻止"叮"一声的系统提示音
                //MessageBox.Show("Ctrl+P 被按下");

                if (checkBoxFrame.Visible==true)
                {
                    checkBoxFrame.Visible = false;
                    checkBoxZero.Visible = false;
                }
                else
                {
                    checkBoxFrame.Visible = true;
                    checkBoxZero.Visible = true;
                }
            }
        }
    }
#if GW
    //public class DIO/*_GW*/
    //{
    //    public const string
    //                 开始 = "D1100.0",
    //                 重置流程 = "D1100.1",
    //                 已读信号 = "D1100.2",
    //                 空运行 = "D1100.3",

    //                 车型代码 = "D1101",
    //                 托盘号 = "D1102",
    //                 连番信息 = "D1103",
    //                 车身编号 = "D1200",

    //                 心跳 = "D1000.0",
    //                 准备好 = "D1000.1",
    //                 运行中 = "D1000.2",
    //                 测量结果 = "D1000.3",
    //                 测量结果完成 = "D1000.4",
    //                 车型代码反馈 = "D1001";


    //    public string Name;
    //    public string
    //                 拍照姿态到位,
    //                 轨迹末点,
    //                 点位号,

    //                 拍照完成,
    //                 点位测量结果,
    //                 屏蔽视觉,
    //                 点位号反馈,
    //                 x坐标实际值,
    //                 y坐标实际值,
    //                 z坐标实际值,
    //                 x坐标偏移值,
    //                 y坐标偏移值,
    //                 z坐标偏移值;

    //    public DIO/*_GW*/(string name)
    //    {
    //        Name = name;
    //        if (name == "L")
    //        {
    //            拍照姿态到位 = "D1110.0";
    //            轨迹末点 = "D1110.1";
    //            点位号 = "D1111";

    //            拍照完成 = "D1010.0";
    //            点位测量结果 = "D1010.1";
    //            屏蔽视觉 = "D1010.2";
    //            点位号反馈 = "D1011";
    //            x坐标实际值 = "D1012";
    //            y坐标实际值 = "D1014";
    //            z坐标实际值 = "D1016";
    //            x坐标偏移值 = "D1018";
    //            y坐标偏移值 = "D1020";
    //            z坐标偏移值 = "D1022";
    //        }
    //        else//R
    //        {
    //            拍照姿态到位 = "D1150.0";
    //            轨迹末点 = "D1150.1";
    //            点位号 = "D1151";

    //            拍照完成 = "D1050.0";
    //            点位测量结果 = "D1050.1";
    //            屏蔽视觉 = "D1050.2";
    //            点位号反馈 = "D1051";
    //            x坐标实际值 = "D1052";
    //            y坐标实际值 = "D1054";
    //            z坐标实际值 = "D1056";
    //            x坐标偏移值 = "D1058";
    //            y坐标偏移值 = "D1060";
    //            z坐标偏移值 = "D1062";
    //        }
    //    }



    //}



#else
    public class DIO
    {
        public const string
                     开始 = "CIO300.0",
                     已读信号 = "CIO300.1",
                     重置流程 = "CIO300.3",

                     车型代码 = "CIO302",
                     连番信息 = "CIO304",
                     托盘号 = "CIO303",

                     空运行 = "CIO300.2",
                     车架号1 = "E0.1042",
                     车架号2 = "E0.1043",
                     车架号3 = "E0.1044",
                     车架号4 = "E0.1045",
                     车架号5 = "E0.1046",
                     车架号6 = "E0.1047",
                     车架号7 = "E0.1048",

                     心跳 = "CIO3000.0",
                     准备好 = "CIO3000.1",
                     运行中 = "CIO3000.2",
                     测量结果可读 = "CIO3000.3",
                     测量结果 = "CIO3000.4";
        public string Name;
        public string
                     拍照姿态到位,
                     轨迹末点,
                     点位号1,
                     点位号2,
                     点位号4,
                     点位号8,

                     拍照完成;

        public DIO(string name)
        {
            Name = name;
            if (name == "L")
            {
                拍照姿态到位 = "CIO301.0";
                轨迹末点 = "CIO301.1";
                点位号1 = "CIO301.2";
                点位号2 = "CIO301.3";
                点位号4 = "CIO301.4";
                点位号8 = "CIO301.5";

                拍照完成 = "CIO3000.8";
            }
            else//R
            {
                拍照姿态到位 = "CIO301.8";
                轨迹末点 = "CIO301.9";
                点位号1 = "CIO301.10";
                点位号2 = "CIO301.11";
                点位号4 = "CIO301.12";
                点位号8 = "CIO301.13";

                拍照完成 = "CIO3000.12";
            }
        }
    }
#endif




}
