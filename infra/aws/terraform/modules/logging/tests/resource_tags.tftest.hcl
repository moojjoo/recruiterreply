mock_provider "aws" {}

run "shared_alerts_and_workload_logs" {
  command = plan
  variables {
    alert_email  = "alerts@example.test"
    tags         = { Owner = "fixture" }
    environments = { dev = 7, test = 7, prod = 30 }
  }
  assert {
    condition = (
      aws_sns_topic.alerts[0].tags["recruiterreply:environment-type"] == "shared" &&
      aws_cloudwatch_metric_alarm.log_delivery["prod"].tags["recruiterreply:environment-type"] == "production" &&
      alltrue([
        for env, label in { dev = "development", test = "test", prod = "production" } :
        aws_cloudwatch_log_group.backend[env].tags["Environment"] == env &&
        aws_cloudwatch_log_group.backend[env].tags["Owner"] == "fixture" &&
        aws_cloudwatch_log_group.backend[env].tags["recruiterreply:environment-type"] == label &&
        aws_cloudwatch_metric_alarm.unhandled_errors[env].tags["recruiterreply:environment-type"] == label
      ])
    )
    error_message = "Identify each workload independently of the shared host and preserve its legacy tags."
  }
}
