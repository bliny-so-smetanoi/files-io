# Alarms depend on the instance; the log group above does not (no dependency cycle with EC2/IAM).

resource "aws_cloudwatch_metric_alarm" "cpu" {
  count               = var.enable_instance_alarms ? 1 : 0
  alarm_name          = "${var.name}-api-high-cpu"
  alarm_description   = "API host CPU above ${var.cpu_threshold}% for 10 minutes"
  comparison_operator = "GreaterThanThreshold"
  evaluation_periods  = 2
  metric_name         = "CPUUtilization"
  namespace           = "AWS/EC2"
  period              = 300
  statistic           = "Average"
  threshold           = var.cpu_threshold
  dimensions          = { InstanceId = var.instance_id }
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alerts.arn]
  ok_actions          = [aws_sns_topic.alerts.arn]
}

# In "standard" credit mode an empty balance throttles the instance to its baseline.
resource "aws_cloudwatch_metric_alarm" "cpu_credits" {
  count               = var.enable_instance_alarms ? 1 : 0
  alarm_name          = "${var.name}-api-low-cpu-credits"
  alarm_description   = "CPU credit balance nearly exhausted (instance will be throttled)"
  comparison_operator = "LessThanThreshold"
  evaluation_periods  = 3
  metric_name         = "CPUCreditBalance"
  namespace           = "AWS/EC2"
  period              = 300
  statistic           = "Minimum"
  threshold           = 20
  dimensions          = { InstanceId = var.instance_id }
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alerts.arn]
}

# Hardware/host failure: EC2 recovers the instance onto healthy hardware (same EBS, EIP, ID).
resource "aws_cloudwatch_metric_alarm" "system_status" {
  count               = var.enable_instance_alarms ? 1 : 0
  alarm_name          = "${var.name}-api-system-status"
  alarm_description   = "System status check failed; automatic recovery triggered"
  comparison_operator = "GreaterThanOrEqualToThreshold"
  evaluation_periods  = 2
  metric_name         = "StatusCheckFailed_System"
  namespace           = "AWS/EC2"
  period              = 60
  statistic           = "Maximum"
  threshold           = 1
  dimensions          = { InstanceId = var.instance_id }
  alarm_actions       = ["arn:${var.partition}:automate:${var.region}:ec2:recover", aws_sns_topic.alerts.arn]
}

resource "aws_cloudwatch_metric_alarm" "instance_status" {
  count               = var.enable_instance_alarms ? 1 : 0
  alarm_name          = "${var.name}-api-instance-status"
  alarm_description   = "Instance status check failed (OS-level problem)"
  comparison_operator = "GreaterThanOrEqualToThreshold"
  evaluation_periods  = 3
  metric_name         = "StatusCheckFailed_Instance"
  namespace           = "AWS/EC2"
  period              = 60
  statistic           = "Maximum"
  threshold           = 1
  dimensions          = { InstanceId = var.instance_id }
  alarm_actions       = [aws_sns_topic.alerts.arn]
}

# Application errors: count JSON log lines with LogLevel Error (structured logs from the API).
resource "aws_cloudwatch_log_metric_filter" "api_errors" {
  name           = "${var.name}-api-errors"
  log_group_name = aws_cloudwatch_log_group.api.name
  pattern        = "{ $.LogLevel = \"Error\" || $.LogLevel = \"Critical\" }"

  metric_transformation {
    name          = "ApiErrors"
    namespace     = "FilesIO/${var.name}"
    value         = "1"
    default_value = "0"
  }
}

resource "aws_cloudwatch_metric_alarm" "api_errors" {
  alarm_name          = "${var.name}-api-errors"
  alarm_description   = "API logged ${var.error_threshold}+ errors in 5 minutes"
  comparison_operator = "GreaterThanOrEqualToThreshold"
  evaluation_periods  = 1
  metric_name         = "ApiErrors"
  namespace           = "FilesIO/${var.name}"
  period              = 300
  statistic           = "Sum"
  threshold           = var.error_threshold
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alerts.arn]
}
