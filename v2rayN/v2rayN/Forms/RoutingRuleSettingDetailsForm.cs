using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;
using v2rayN.Base;
using v2rayN.Handler;
using v2rayN.Mode;
using v2rayN.Resx;

namespace v2rayN.Forms
{
    public partial class RoutingRuleSettingDetailsForm : BaseForm
    {
        public RulesItem rulesItem
        {
            get; set;
        }

        private GroupBox groupBoxProcess;
        private TextBox txtProcess;

        public RoutingRuleSettingDetailsForm()
        {
            InitializeComponent();

            groupBox1.Dock = DockStyle.None;
            groupBox2.Dock = DockStyle.None;
            groupBoxProcess = new GroupBox
            {
                Text = "Process",
                Padding = new Padding(6),
                Dock = DockStyle.None,
            };
            txtProcess = new TextBox
            {
                Multiline = true,
                AcceptsReturn = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
            };
            groupBoxProcess.Controls.Add(txtProcess);
            panel2.Controls.Add(groupBoxProcess);
            txtDomain.Dock = DockStyle.Fill;
            txtIP.Dock = DockStyle.Fill;
            panel2.Resize += (sender, args) => LayoutRuleEditors();
            LayoutRuleEditors();
        }

        private void LayoutRuleEditors()
        {
            var width = panel2.ClientSize.Width;
            var height = panel2.ClientSize.Height;
            var columnWidth = width / 3;

            groupBox1.SetBounds(0, 0, columnWidth, height);
            groupBox2.SetBounds(columnWidth, 0, columnWidth, height);
            groupBoxProcess.SetBounds(columnWidth * 2, 0, width - columnWidth * 2, height);
        }

        private void RoutingRuleSettingDetailsForm_Load(object sender, EventArgs e)
        {
            if (Utils.IsNullOrEmpty(rulesItem.outboundTag))
            {
                ClearBind();
            }
            else
            {
                BindingData();
            }
        }

        private void EndBindingData()
        {
            if (rulesItem != null)
            {
                rulesItem.port = txtPort.Text.TrimEx();

                var inboundTag = new List<String>();
                for (int i = 0; i < clbInboundTag.Items.Count; i++)
                {
                    if (clbInboundTag.GetItemChecked(i))
                    {
                        inboundTag.Add(clbInboundTag.Items[i].ToString());
                    }
                }
                rulesItem.inboundTag = inboundTag;
                rulesItem.outboundTag = cmbOutboundTag.Text;
                if (chkAutoSort.Checked)
                {
                    rulesItem.domain = Utils.String2ListSorted(txtDomain.Text);
                    rulesItem.ip = Utils.String2ListSorted(txtIP.Text);
                }
                else
                {
                    rulesItem.domain = Utils.String2List(txtDomain.Text);
                    rulesItem.ip = Utils.String2List(txtIP.Text);
                }

                rulesItem.process = Utils.String2List(txtProcess.Text)
                    .Select(item => item.Trim())
                    .Where(item => !string.IsNullOrEmpty(item))
                    .ToList();

                var protocol = new List<string>();
                for (int i = 0; i < clbProtocol.Items.Count; i++)
                {
                    if (clbProtocol.GetItemChecked(i))
                    {
                        protocol.Add(clbProtocol.Items[i].ToString());
                    }
                }
                rulesItem.protocol = protocol;
                rulesItem.enabled = chkEnabled.Checked;
            }
        }
        private void BindingData()
        {
            if (rulesItem != null)
            {
                txtPort.Text = rulesItem.port ?? string.Empty;
                cmbOutboundTag.Text = rulesItem.outboundTag;
                txtDomain.Text = Utils.List2String(rulesItem.domain, true);
                txtIP.Text = Utils.List2String(rulesItem.ip, true);
                txtProcess.Text = Utils.List2String(rulesItem.process, true);

                if (rulesItem.inboundTag != null)
                {
                    for (int i = 0; i < clbInboundTag.Items.Count; i++)
                    {
                        if (rulesItem.inboundTag.Contains(clbInboundTag.Items[i].ToString()))
                        {
                            clbInboundTag.SetItemChecked(i, true);
                        }
                    }
                }

                if (rulesItem.protocol != null)
                {
                    for (int i = 0; i < clbProtocol.Items.Count; i++)
                    {
                        if (rulesItem.protocol.Contains(clbProtocol.Items[i].ToString()))
                        {
                            clbProtocol.SetItemChecked(i, true);
                        }
                    }
                }
                chkEnabled.Checked = rulesItem.enabled;
            }
        }
        private void ClearBind()
        {
            txtPort.Text = string.Empty;
            cmbOutboundTag.Text = Global.agentTag;
            txtDomain.Text = string.Empty;
            txtIP.Text = string.Empty;
            txtProcess.Text = string.Empty;
            chkEnabled.Checked = true;
        }
        private void btnOK_Click(object sender, EventArgs e)
        {
            EndBindingData();

            bool hasRule =
                rulesItem.domain != null && rulesItem.domain.Count > 0
                || rulesItem.ip != null && rulesItem.ip.Count > 0
                || rulesItem.protocol != null && rulesItem.protocol.Count > 0
                || rulesItem.process != null && rulesItem.process.Count > 0
                || !Utils.IsNullOrEmpty(rulesItem.port);

            if (!hasRule)
            {
                UI.ShowWarning(string.Format(ResUI.RoutingRuleDetailRequiredTips, "Port/Protocol/Domain/IP/Process"));
                return;
            }

            DialogResult = DialogResult.OK;
        }

        private void btnClose_Click(object sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
        }

        private void linkRuleobjectDoc_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            Process.Start("https://www.v2fly.org/config/routing.html#ruleobject");
        }
    }
}
