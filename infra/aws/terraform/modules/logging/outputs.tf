output "backend_log_group_arns" {
  value = { for environment, group in aws_cloudwatch_log_group.backend : environment => group.arn }
}

output "backend_log_group_names" {
  value = { for environment, group in aws_cloudwatch_log_group.backend : environment => group.name }
}

output "alert_topic_arn" {
  value = local.alert_topic_arn
}

output "alarm_names" {
  value = concat(
    [for alarm in aws_cloudwatch_metric_alarm.unhandled_errors : alarm.alarm_name],
    [for alarm in aws_cloudwatch_metric_alarm.log_delivery : alarm.alarm_name]
  )
}
