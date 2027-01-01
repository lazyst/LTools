using System.Collections.Generic;

namespace LTools.Features.UserUi;

/// <summary>编辑器里可选的一份 <c>ui.xaml</c> 官方模板。</summary>
internal sealed record XamlTemplate(string Id, string Name, string Description, string Xaml);

/// <summary>
/// 官方 <c>ui.xaml</c> 模板库：全部是不依赖新控件类的纯 XAML 组合，
/// 统一带 <c>lt:</c> / <c>ui:</c> 命名空间、DynamicResource 主题键和 <c>sub:</c> 占位事件。
/// 改模板时同步 docs/ui-kit.md 的清单与 UserUiSuite 的逐份断言。
/// </summary>
internal static class XamlTemplates
{
    private const string ThemeRoot =
        "Background=\"{DynamicResource BgBrush}\" Foreground=\"{DynamicResource TextBrush}\" "
        + "FontFamily=\"{DynamicResource UiFont}\" FontSize=\"{DynamicResource FontSizeBody}\"";

    public static IReadOnlyList<XamlTemplate> All { get; } = new[]
    {
        new XamlTemplate(
            "info-card",
            "信息卡片 / 确认",
            "标题 + 说明 + 确认 / 取消，适合结果反馈或危险操作前确认。",
            $$$"""
            <!-- 模板：信息卡片 / 确认。把 {Binding 键} 换成动作变量；为 sub:确认 建同名动作内子动作并声明输出变量。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="信息" Width="460" Height="300"
                    {{{ThemeRoot}}}>
                <Grid Margin="20">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="*"/>
                        <RowDefinition Height="Auto"/>
                    </Grid.RowDefinitions>
                    <ui:Card Header="信息">
                        <StackPanel>
                            <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}"/>
                            <TextBlock Text="{Binding 说明}" TextWrapping="Wrap" Margin="0,8,0,0"
                                       Foreground="{DynamicResource SecondaryTextBrush}"/>
                            <TextBlock Text="{Binding 状态}" Style="{DynamicResource LtMuted}" Margin="0,12,0,0"/>
                        </StackPanel>
                    </ui:Card>
                    <StackPanel Grid.Row="1" Orientation="Horizontal" HorizontalAlignment="Right" Margin="0,12,0,0">
                        <Button Content="确认" MinWidth="88" Style="{DynamicResource BtnPrimary}"
                                lt:Att.Action="sub:确认"/>
                        <Button Content="取消" MinWidth="88" Margin="8,0,0,0" Style="{DynamicResource BtnGhost}"
                                lt:Att.Action="close"/>
                    </StackPanel>
                </Grid>
            </Window>
            """),

        new XamlTemplate(
            "list-toolbar",
            "列表选择 + 工具栏 + 空状态",
            "工具栏、列表选中、列表级 selectionchanged 与列表为空时的 EmptyState。",
            $$$"""
            <!-- 模板：列表选择 + 工具栏 + 空状态。列表用列表级 selectionchanged；不要给 ItemTemplate 里逐项放 lt:Att.Action。为 sub:* 建同名动作内子动作。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="列表" Width="760" Height="520"
                    {{{ThemeRoot}}}>
                <Grid Margin="20">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="*"/>
                        <RowDefinition Height="Auto"/>
                    </Grid.RowDefinitions>
                    <DockPanel>
                        <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                            <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}"/>
                            <ui:Badge Content="{Binding 项目.Count}" Tone="info" Margin="10,2,0,0"
                                      VerticalAlignment="Center"/>
                        </StackPanel>
                        <ui:Toolbar HorizontalAlignment="Right">
                            <Button Content="添加" Style="{DynamicResource LtToolbarButton}"
                                    lt:Att.Action="sub:添加"/>
                            <Button Content="删除" Style="{DynamicResource BtnDanger}"
                                    lt:Att.Action="sub:删除"/>
                        </ui:Toolbar>
                    </DockPanel>
                    <Border Grid.Row="1" Margin="0,12,0,12" Background="{DynamicResource SurfaceBrush}"
                            BorderBrush="{DynamicResource BorderBrush}" BorderThickness="1" CornerRadius="6"
                            Padding="4">
                        <Grid>
                            <ListBox ItemsSource="{Binding 项目}"
                                     SelectedIndex="{Binding 选中下标, Mode=TwoWay}"
                                     DisplayMemberPath="name"
                                     lt:Att.Action="sub:选择"/>
                            <ui:EmptyState Title="还没有内容" Description="点「添加」或把文件拖进来。">
                                <ui:EmptyState.Style>
                                    <Style TargetType="ui:EmptyState"
                                           BasedOn="{StaticResource {x:Type ui:EmptyState}}">
                                        <Setter Property="Visibility" Value="Collapsed"/>
                                        <Style.Triggers>
                                            <DataTrigger Binding="{Binding 项目.Count}" Value="0">
                                                <Setter Property="Visibility" Value="Visible"/>
                                            </DataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </ui:EmptyState.Style>
                            </ui:EmptyState>
                        </Grid>
                    </Border>
                    <TextBlock Grid.Row="2" Text="{Binding 状态}" Style="{DynamicResource LtMuted}"/>
                </Grid>
            </Window>
            """),

        new XamlTemplate(
            "form-card",
            "表单卡片",
            "ui:Field 包裹输入框 / 下拉 / 复选框 / 滑块，错误提示用 ui:Callout，带提交 / 取消。",
            $$$"""
            <!-- 模板：表单卡片。输入框更新只需在提交时读状态；为 sub:提交 建同名动作内子动作，失败时把原因写回错误提示变量。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="填写信息" Width="520" Height="600"
                    {{{ThemeRoot}}}>
                <Grid Margin="20">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="*"/>
                        <RowDefinition Height="Auto"/>
                    </Grid.RowDefinitions>
                    <ScrollViewer VerticalScrollBarVisibility="Auto">
                        <StackPanel>
                            <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}" Margin="0,0,0,12"/>
                            <ui:Card Header="基本信息">
                                <StackPanel>
                                    <ui:Field Header="名称" Hint="必填">
                                        <TextBox Text="{Binding 名称, UpdateSourceTrigger=PropertyChanged}"/>
                                    </ui:Field>
                                    <ui:Field Header="类型">
                                        <ComboBox SelectedIndex="{Binding 类型下标, Mode=TwoWay}">
                                            <ComboBoxItem Content="图片"/>
                                            <ComboBoxItem Content="文档"/>
                                            <ComboBoxItem Content="其他"/>
                                        </ComboBox>
                                    </ui:Field>
                                    <ui:Field Header="数量">
                                        <Slider Minimum="0" Maximum="10" Value="{Binding 数量, Mode=TwoWay}"
                                                TickFrequency="1" IsSnapToTickEnabled="True"/>
                                    </ui:Field>
                                    <ui:Field Header="选项">
                                        <StackPanel>
                                            <CheckBox Content="自动保存" IsChecked="{Binding 自动保存, Mode=TwoWay}"/>
                                            <CheckBox Content="完成后通知" IsChecked="{Binding 通知, Mode=TwoWay}"
                                                      Margin="0,6,0,0"/>
                                        </StackPanel>
                                    </ui:Field>
                                    <ui:Callout Tone="error" Title="保存失败">
                                        <ui:Callout.Style>
                                            <Style TargetType="ui:Callout"
                                                   BasedOn="{StaticResource {x:Type ui:Callout}}">
                                                <Style.Triggers>
                                                    <DataTrigger Binding="{Binding 错误提示}" Value="">
                                                        <Setter Property="Visibility" Value="Collapsed"/>
                                                    </DataTrigger>
                                                </Style.Triggers>
                                            </Style>
                                        </ui:Callout.Style>
                                        <TextBlock Text="{Binding 错误提示}" TextWrapping="Wrap"/>
                                    </ui:Callout>
                                </StackPanel>
                            </ui:Card>
                        </StackPanel>
                    </ScrollViewer>
                    <StackPanel Grid.Row="1" Orientation="Horizontal" HorizontalAlignment="Right" Margin="0,12,0,0">
                        <Button Content="提交" MinWidth="88" Style="{DynamicResource BtnPrimary}"
                                lt:Att.Action="sub:提交"/>
                        <Button Content="取消" MinWidth="88" Margin="8,0,0,0"
                                Style="{DynamicResource BtnGhost}" lt:Att.Action="close"/>
                    </StackPanel>
                </Grid>
            </Window>
            """),

        new XamlTemplate(
            "settings-tabs",
            "设置页（页签 + 单选）",
            "TabControl 页签 + RadioButton 单选 / 下拉 / 滑块 / 开关，底部应用按钮。",
            $$$"""
            <!-- 模板：设置页。TabControl / RadioButton 使用用户窗口默认主题样式；为 sub:应用 / sub:切换页 建同名动作内子动作。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="设置" Width="680" Height="540"
                    {{{ThemeRoot}}}>
                <Grid Margin="20">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="*"/>
                        <RowDefinition Height="Auto"/>
                    </Grid.RowDefinitions>
                    <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}"/>
                    <TabControl Grid.Row="1" Margin="0,12"
                                SelectedIndex="{Binding 当前页, Mode=TwoWay}"
                                lt:Att.Action="sub:切换页">
                        <TabItem Header="常规">
                            <StackPanel Margin="0,12,0,0">
                                <ui:Field Header="显示名称">
                                    <TextBox Text="{Binding 名称, UpdateSourceTrigger=PropertyChanged}"/>
                                </ui:Field>
                                <ui:Field Header="启动方式">
                                    <StackPanel>
                                        <RadioButton GroupName="启动方式" Content="自动"
                                                     IsChecked="{Binding 自动启动, Mode=TwoWay}"/>
                                        <RadioButton GroupName="启动方式" Content="手动" Margin="0,6,0,0"
                                                     IsChecked="{Binding 手动启动, Mode=TwoWay}"/>
                                    </StackPanel>
                                </ui:Field>
                                <ui:Field Header="保存位置">
                                    <ComboBox SelectedIndex="{Binding 位置下标, Mode=TwoWay}">
                                        <ComboBoxItem Content="默认目录"/>
                                        <ComboBoxItem Content="最近使用目录"/>
                                    </ComboBox>
                                </ui:Field>
                            </StackPanel>
                        </TabItem>
                        <TabItem Header="高级">
                            <StackPanel Margin="0,12,0,0">
                                <ui:Switch Content="开启日志" IsChecked="{Binding 日志, Mode=TwoWay}"/>
                                <ui:Field Header="超时（秒）" Margin="0,12,0,0">
                                    <Slider Minimum="1" Maximum="60" Value="{Binding 超时, Mode=TwoWay}"
                                            TickFrequency="1" IsSnapToTickEnabled="True"/>
                                </ui:Field>
                                <TextBlock Text="{Binding 状态}" Style="{DynamicResource LtMuted}"
                                           TextWrapping="Wrap"/>
                            </StackPanel>
                        </TabItem>
                    </TabControl>
                    <StackPanel Grid.Row="2" Orientation="Horizontal" HorizontalAlignment="Right">
                        <Button Content="应用" MinWidth="88" Style="{DynamicResource BtnPrimary}"
                                lt:Att.Action="sub:应用"/>
                        <Button Content="关闭" MinWidth="88" Margin="8,0,0,0"
                                Style="{DynamicResource BtnGhost}" lt:Att.Action="close"/>
                    </StackPanel>
                </Grid>
            </Window>
            """),

        new XamlTemplate(
            "master-detail",
            "主从分栏 + 页签",
            "左侧列表 + GridSplitter + 右侧 TabControl 详情页。",
            $$$"""
            <!-- 模板：主从分栏 + 页签。列表选中走列表级 selectionchanged；为 sub:新建 / 刷新 / 选中 建同名动作内子动作。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="主从分栏" Width="860" Height="560"
                    {{{ThemeRoot}}}>
                <Grid Margin="20">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="*"/>
                    </Grid.RowDefinitions>
                    <DockPanel Margin="0,0,0,12">
                        <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}"/>
                        <ui:Toolbar HorizontalAlignment="Right">
                            <Button Content="新建" Style="{DynamicResource LtToolbarButton}"
                                    lt:Att.Action="sub:新建"/>
                            <Button Content="刷新" Style="{DynamicResource LtToolbarButton}"
                                    lt:Att.Action="sub:刷新"/>
                        </ui:Toolbar>
                    </DockPanel>
                    <Grid Grid.Row="1">
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width="240" MinWidth="160"/>
                            <ColumnDefinition Width="Auto"/>
                            <ColumnDefinition Width="*" MinWidth="280"/>
                        </Grid.ColumnDefinitions>
                        <Border Background="{DynamicResource SurfaceBrush}" BorderBrush="{DynamicResource BorderBrush}"
                                BorderThickness="1" CornerRadius="6" Padding="4">
                            <ListBox ItemsSource="{Binding 项目}"
                                     SelectedIndex="{Binding 选中下标, Mode=TwoWay}"
                                     DisplayMemberPath="name"
                                     lt:Att.Action="sub:选中"/>
                        </Border>
                        <GridSplitter Grid.Column="1" Width="8" HorizontalAlignment="Center"
                                      VerticalAlignment="Stretch" Background="Transparent"/>
                        <TabControl Grid.Column="2" SelectedIndex="{Binding 详情页, Mode=TwoWay}">
                            <TabItem Header="概览">
                                <StackPanel Margin="12">
                                    <TextBlock Text="{Binding 当前名称}" Style="{DynamicResource LtHeading}"/>
                                    <TextBlock Text="{Binding 当前说明}" TextWrapping="Wrap" Margin="0,8,0,0"/>
                                    <TextBlock Text="{Binding 状态}" Style="{DynamicResource LtMuted}" Margin="0,12,0,0"/>
                                </StackPanel>
                            </TabItem>
                            <TabItem Header="详情">
                                <StackPanel Margin="12">
                                    <ui:Field Header="名称">
                                        <TextBox Text="{Binding 当前名称, UpdateSourceTrigger=PropertyChanged}"/>
                                    </ui:Field>
                                    <ui:Field Header="备注">
                                        <TextBox Text="{Binding 当前说明, UpdateSourceTrigger=PropertyChanged}"
                                                 AcceptsReturn="True" TextWrapping="Wrap" MinHeight="90"/>
                                    </ui:Field>
                                </StackPanel>
                            </TabItem>
                        </TabControl>
                    </Grid>
                </Grid>
            </Window>
            """),

        new XamlTemplate(
            "image-crop",
            "图片预览 / 裁剪",
            "ImageList + ImagePreview + CropBox，裁剪值用归一化坐标字符串绑定。",
            $$$"""
            <!-- 模板：图片预览 / 裁剪。图片路径由动作变量传入（不要写相对路径）；为 sub:* 建同名动作内子动作。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="图片预览" Width="920" Height="660"
                    {{{ThemeRoot}}}>
                <Grid Margin="16">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="*"/>
                        <RowDefinition Height="Auto"/>
                    </Grid.RowDefinitions>
                    <DockPanel>
                        <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}"/>
                        <ui:Toolbar HorizontalAlignment="Right">
                            <Button Content="选择图片" Style="{DynamicResource LtToolbarButton}"
                                    lt:Att.Action="sub:选图"/>
                            <Button Content="旋转" Style="{DynamicResource LtToolbarButton}"
                                    lt:Att.Action="sub:旋转"/>
                            <Button Content="裁剪" Style="{DynamicResource LtToolbarButton}"
                                    lt:Att.Action="sub:裁剪"/>
                        </ui:Toolbar>
                    </DockPanel>
                    <Grid Grid.Row="1" Margin="0,12">
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width="280"/>
                            <ColumnDefinition Width="*"/>
                        </Grid.ColumnDefinitions>
                        <Border Background="{DynamicResource SurfaceAltBrush}" CornerRadius="8" Padding="4">
                            <ui:ImageList ItemsSource="{Binding 图片}"
                                          SelectedIndex="{Binding 当前下标, Mode=TwoWay}"
                                          Padding="0" lt:Att.Action="sub:选择">
                                <ui:ImageList.ItemTemplate>
                                    <DataTemplate>
                                        <StackPanel Width="236" Margin="2">
                                            <Border Background="{DynamicResource SurfaceAltBrush}" CornerRadius="6" Height="130">
                                                <Image Source="{Binding}" Stretch="UniformToFill" Margin="2"/>
                                            </Border>
                                            <TextBlock Text="{Binding}" TextTrimming="CharacterEllipsis" FontSize="11"
                                                       Foreground="{DynamicResource SecondaryTextBrush}" Margin="0,4,0,0"/>
                                        </StackPanel>
                                    </DataTemplate>
                                </ui:ImageList.ItemTemplate>
                            </ui:ImageList>
                        </Border>
                        <Grid Grid.Column="1" Margin="12,0,0,0">
                            <Grid.RowDefinitions>
                                <RowDefinition Height="*"/>
                                <RowDefinition Height="*"/>
                            </Grid.RowDefinitions>
                            <Border Background="{DynamicResource SurfaceAltBrush}" CornerRadius="8" Padding="8">
                                <ui:ImagePreview Source="{Binding 当前图片}"/>
                            </Border>
                            <Border Grid.Row="1" Margin="0,8,0,0" Background="{DynamicResource SurfaceAltBrush}"
                                    CornerRadius="8" Padding="8">
                                <Grid>
                                    <TextBlock Text="在图上拖出裁剪区域" Style="{DynamicResource LtMuted}"
                                               HorizontalAlignment="Center" VerticalAlignment="Center"/>
                                    <ui:CropBox Source="{Binding 当前图片}" Crop="{Binding 裁剪}"/>
                                </Grid>
                            </Border>
                        </Grid>
                    </Grid>
                    <DockPanel Grid.Row="2">
                        <TextBlock Text="{Binding 状态}" Style="{DynamicResource LtMuted}"
                                   VerticalAlignment="Center" TextWrapping="Wrap"/>
                        <StackPanel Orientation="Horizontal" HorizontalAlignment="Right">
                            <Button Content="打印" MinWidth="96" Style="{DynamicResource BtnPrimary}"
                                    lt:Att.Action="sub:打印"/>
                            <Button Content="关闭" MinWidth="88" Margin="8,0,0,0"
                                    Style="{DynamicResource BtnGhost}" lt:Att.Action="close"/>
                        </StackPanel>
                    </DockPanel>
                </Grid>
            </Window>
            """),

        new XamlTemplate(
            "progress-status",
            "进度 / 状态反馈",
            "ProgressBar + 状态文本 + 取消，用于窗口内进度展示；独立长任务进度窗优先用 ui.progress。",
            $$$"""
            <!-- 模板：进度 / 状态反馈。长任务独立进度窗优先用 ui.progress；这里用于窗口内展示绑定进度。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    Title="处理进度" Width="520" Height="280"
                    {{{ThemeRoot}}}>
                <Grid Margin="20">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="*"/>
                        <RowDefinition Height="Auto"/>
                    </Grid.RowDefinitions>
                    <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}"/>
                    <TextBlock Grid.Row="1" Text="{Binding 状态}" TextWrapping="Wrap" Margin="0,10,0,0"/>
                    <ProgressBar Grid.Row="2" Margin="0,14,0,6" Minimum="0" Maximum="100"
                                 Value="{Binding 进度, Mode=OneWay}"/>
                    <TextBlock Grid.Row="3" Text="{Binding 说明}" Style="{DynamicResource LtMuted}"
                               TextWrapping="Wrap" VerticalAlignment="Top"/>
                    <StackPanel Grid.Row="4" Orientation="Horizontal" HorizontalAlignment="Right" Margin="0,12,0,0">
                        <Button Content="取消" MinWidth="88" Style="{DynamicResource BtnGhostDanger}"
                                lt:Att.Action="close"/>
                    </StackPanel>
                </Grid>
            </Window>
            """),

        new XamlTemplate(
            "drop-shortcuts",
            "拖放文件 / 快捷键",
            "文件拖入 + 窗口 keydown + EmptyState + 选择文件按钮（子动作里用 file 的 select 操作）。",
            $$$"""
            <!-- 模板：拖放文件 / 快捷键。拖入给 uiFiles，按键给 uiKey；「选择文件」子动作里用 file（operation=select），输出路径变量。为 sub:* 建同名动作内子动作。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="添加文件" Width="700" Height="480"
                    lt:Att.Event="keydown" lt:Att.Action="sub:快捷键"
                    {{{ThemeRoot}}}>
                <Grid Margin="20">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="*"/>
                        <RowDefinition Height="Auto"/>
                    </Grid.RowDefinitions>
                    <DockPanel>
                        <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}"/>
                        <ui:Toolbar HorizontalAlignment="Right">
                            <Button Content="选择文件…" Style="{DynamicResource LtToolbarButton}"
                                    lt:Att.Action="sub:选文件"/>
                            <Button Content="清空" Style="{DynamicResource LtToolbarButton}"
                                    lt:Att.Action="sub:清空"/>
                        </ui:Toolbar>
                    </DockPanel>
                    <Border Grid.Row="1" Margin="0,12" Background="{DynamicResource SurfaceAltBrush}"
                            BorderBrush="{DynamicResource BorderBrush}" BorderThickness="1" CornerRadius="8"
                            Padding="8" AllowDrop="True" lt:Att.Event="drop" lt:Att.Action="sub:放入文件">
                        <Grid>
                            <ListBox ItemsSource="{Binding 文件}"
                                     SelectedIndex="{Binding 当前下标, Mode=TwoWay}"
                                     lt:Att.Action="sub:选择"/>
                            <ui:EmptyState Title="把文件拖到这里"
                                           Description="也可以按 Ctrl+V 粘贴，或点「选择文件…」。">
                                <ui:EmptyState.Style>
                                    <Style TargetType="ui:EmptyState"
                                           BasedOn="{StaticResource {x:Type ui:EmptyState}}">
                                        <Setter Property="Visibility" Value="Collapsed"/>
                                        <Style.Triggers>
                                            <DataTrigger Binding="{Binding 文件.Count}" Value="0">
                                                <Setter Property="Visibility" Value="Visible"/>
                                            </DataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </ui:EmptyState.Style>
                            </ui:EmptyState>
                        </Grid>
                    </Border>
                    <DockPanel Grid.Row="2">
                        <TextBlock Text="{Binding 状态}" Style="{DynamicResource LtMuted}"
                                   VerticalAlignment="Center" TextWrapping="Wrap"/>
                        <StackPanel Orientation="Horizontal" HorizontalAlignment="Right">
                            <Button Content="确定" MinWidth="88" Style="{DynamicResource BtnPrimary}"
                                    lt:Att.Action="sub:确定"/>
                            <Button Content="取消" MinWidth="88" Margin="8,0,0,0"
                                    Style="{DynamicResource BtnGhost}" lt:Att.Action="close"/>
                        </StackPanel>
                    </DockPanel>
                </Grid>
            </Window>
            """),

        new XamlTemplate(
            "collapsible-settings",
            "可折叠设置分组",
            "Expander 分组 + 下拉 / 开关 / 滑块 / 单选，底部保存按钮。",
            $$$"""
            <!-- 模板：可折叠设置分组。Expander 已跟随主题；为 sub:保存 建同名动作内子动作并声明输出变量。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="设置" Width="620" Height="560"
                    {{{ThemeRoot}}}>
                <ScrollViewer VerticalScrollBarVisibility="Auto">
                    <StackPanel Margin="20">
                        <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}" Margin="0,0,0,8"/>
                        <Expander Header="常规" IsExpanded="True">
                            <StackPanel Margin="0,10,0,4">
                                <ui:Field Header="语言">
                                    <ComboBox SelectedIndex="{Binding 语言下标, Mode=TwoWay}">
                                        <ComboBoxItem Content="简体中文"/>
                                        <ComboBoxItem Content="English"/>
                                    </ComboBox>
                                </ui:Field>
                                <ui:Switch Content="启动时检查更新" IsChecked="{Binding 检查更新, Mode=TwoWay}"/>
                            </StackPanel>
                        </Expander>
                        <Separator Margin="0,8"/>
                        <Expander Header="高级">
                            <StackPanel Margin="0,10,0,4">
                                <ui:Field Header="缓存天数">
                                    <Slider Minimum="1" Maximum="30" Value="{Binding 缓存天数, Mode=TwoWay}"
                                            TickFrequency="1" IsSnapToTickEnabled="True"/>
                                </ui:Field>
                                <ui:Field Header="模式">
                                    <StackPanel>
                                        <RadioButton GroupName="模式" Content="标准"
                                                     IsChecked="{Binding 标准模式, Mode=TwoWay}"/>
                                        <RadioButton GroupName="模式" Content="紧凑" Margin="0,6,0,0"
                                                     IsChecked="{Binding 紧凑模式, Mode=TwoWay}"/>
                                    </StackPanel>
                                </ui:Field>
                            </StackPanel>
                        </Expander>
                        <Separator Margin="0,8"/>
                        <Expander Header="关于">
                            <TextBlock Text="{Binding 说明}" TextWrapping="Wrap"
                                       Foreground="{DynamicResource SecondaryTextBrush}" Margin="0,10,0,4"/>
                        </Expander>
                        <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" Margin="0,16,0,0">
                            <Button Content="保存" MinWidth="88" Style="{DynamicResource BtnPrimary}"
                                    lt:Att.Action="sub:保存"/>
                            <Button Content="关闭" MinWidth="88" Margin="8,0,0,0"
                                    Style="{DynamicResource BtnGhost}" lt:Att.Action="close"/>
                        </StackPanel>
                    </StackPanel>
                </ScrollViewer>
            </Window>
            """),

        new XamlTemplate(
            "empty-start",
            "空状态 / 首屏",
            "EmptyState + 开始 / 关闭按钮，用于还没内容时的首屏引导。",
            $$$"""
            <!-- 模板：空状态 / 首屏。为 sub:开始 建同名动作内子动作，完成后用输出变量更新窗口或关闭。 -->
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="开始" Width="640" Height="440"
                    {{{ThemeRoot}}}>
                <Grid Margin="20">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="*"/>
                        <RowDefinition Height="Auto"/>
                    </Grid.RowDefinitions>
                    <TextBlock Text="{Binding 标题}" Style="{DynamicResource LtHeading}"/>
                    <ui:EmptyState Grid.Row="1" Title="还没有内容" Description="{Binding 说明}"/>
                    <StackPanel Grid.Row="2" Orientation="Horizontal" HorizontalAlignment="Center">
                        <Button Content="开始" MinWidth="96" Style="{DynamicResource BtnPrimary}"
                                lt:Att.Action="sub:开始"/>
                        <Button Content="关闭" MinWidth="88" Margin="8,0,0,0"
                                Style="{DynamicResource BtnGhost}" lt:Att.Action="close"/>
                    </StackPanel>
                </Grid>
            </Window>
            """),
    };
}
