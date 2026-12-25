locals {
  alert_topic_arn = var.alert_topic_arn != null ? var.alert_topic_arn : (var.alert_email == null ? null : aws_sns_topic.alerts[0].arn)
  alarm_actions   = local.alert_topic_arn == null ? [] : [local.alert_topic_arn]
  tags            = merge({ Application = var.app_name, ManagedBy = "terraform", Component = "observability" }, var.tags)
}

resource "aws_cloudwatch_log_group" "backend" {
  for_each          = var.environments
  name              = "/recruiterreply/${each.key}/backend"
  retention_in_days = each.value
  skip_destroy      = true
  tags              = merge(local.tags, { Environment = each.key }, module.resource_tags.by_environment[each.key])
}

resource "aws_cloudwatch_log_metric_filter" "unhandled_errors" {
  for_each       = var.environments
  name           = "recruiterreply-${each.key}-unhandled-errors"
  log_group_name = aws_cloudwatch_log_group.backend[each.key].name
  pattern        = "{ $.EventName = \"UnhandledRequestException\" }"

  metric_transformation {
    name      = "UnhandledRequestException"
    namespace = "RecruiterReply/${each.key}"
    value     = "1"
  }
}

resource "aws_cloudwatch_metric_alarm" "unhandled_errors" {
  for_each            = var.environments
  alarm_name          = "recruiterreply-${each.key}-unhandled-errors"
  alarm_description   = "Sustained unhandled application exceptions in ${each.key}."
  namespace           = "RecruiterReply/${each.key}"
  metric_name         = aws_cloudwatch_log_metric_filter.unhandled_errors[each.key].metric_transformation[0].name
  statistic           = "Sum"
  period              = 300
  evaluation_periods  = 1
  datapoints_to_alarm = 1
  threshold           = each.key == "prod" ? 5 : 10
  comparison_operator = "GreaterThanOrEqualToThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = local.alarm_actions
  ok_actions          = local.alarm_actions
  tags                = merge(local.tags, { Environment = each.key }, module.resource_tags.by_environment[each.key])
}

# A silent log group looks healthy to the error alarm above, so alert when an
# environment stops delivering backend logs (RR-854).
resource "aws_cloudwatch_metric_alarm" "log_delivery" {
  for_each            = toset([for environment in var.log_delivery_environments : environment if contains(keys(var.environments), environment)])
  alarm_name          = "recruiterreply-${each.key}-backend-logs-missing"
  alarm_description   = "No backend log events reached /recruiterreply/${each.key}/backend for ${var.log_delivery_missing_hours} hours. Check the container's awslogs driver."
  namespace           = "AWS/Logs"
  metric_name         = "IncomingLogEvents"
  dimensions          = { LogGroupName = aws_cloudwatch_log_group.backend[each.key].name }
  statistic           = "Sum"
  period              = 3600
  evaluation_periods  = var.log_delivery_missing_hours
  datapoints_to_alarm = var.log_delivery_missing_hours
  threshold           = 1
  comparison_operator = "LessThanThreshold"
  treat_missing_data  = "breaching"
  alarm_actions       = local.alarm_actions
  ok_actions          = local.alarm_actions
  tags                = merge(local.tags, { Environment = each.key }, module.resource_tags.by_environment[each.key])
}

resource "aws_sns_topic" "alerts" {
  count = var.alert_email == null ? 0 : 1
  name  = "${var.app_name}-backend-alerts"
  tags  = merge(local.tags, module.resource_tags.by_environment["shared"])
}

resource "aws_sns_topic_subscription" "alert_email" {
  count     = var.alert_email == null ? 0 : 1
  topic_arn = aws_sns_topic.alerts[0].arn
  protocol  = "email"
  endpoint  = var.alert_email
}

module "resource_tags" {
  source = "../resource_tags"
}
