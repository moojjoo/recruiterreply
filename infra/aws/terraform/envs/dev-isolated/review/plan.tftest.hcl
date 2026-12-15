# Explicit provider-backed plan only. Run with -test-directory=review -var-file=pilot.tfvars.
run "disconnected_pilot" {
  command = plan

  assert {
    condition = (
      var.foundation.pilot &&
      aws_instance.dev[0].instance_type == "t3.small" &&
      aws_instance.dev[0].iam_instance_profile == "recruiterreply-dev-isolated-host" &&
      !aws_instance.dev[0].associate_public_ip_address &&
      !aws_subnet.dev[0].map_public_ip_on_launch &&
      length(aws_security_group.dev[0].ingress) == 0 &&
      length(aws_security_group.dev[0].egress) == 0
    )
    error_message = "Expected the disconnected, profiled t3.small pilot."
  }
}
