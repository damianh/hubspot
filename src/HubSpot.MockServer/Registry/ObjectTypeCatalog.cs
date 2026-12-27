namespace DamianH.HubSpot.MockServer.Registry;

internal static class ObjectTypeCatalog
{
    public static void SeedStandardObjects(ObjectTypeRegistry registry, DateTimeOffset now)
    {
        // 0-1 Contacts
        Register(registry, now, "0-1", "contacts", "Contact", "Contacts", "contacts", "email",
            ["firstname", "lastname", "company", "phone"],
            ["email", "firstname", "lastname", "company", "phone", "jobtitle"],
            ["contact", "contacts", "0-1"],
            groups: [("contactinformation", "Contact information")],
            props:
            [
                P("email", "Email", "string", "text", "contactinformation", "Contact's email address", hasUniqueValue: true),
                P("firstname", "First Name", "string", "text", "contactinformation"),
                P("lastname", "Last Name", "string", "text", "contactinformation"),
                P("phone", "Phone Number", "string", "text", "contactinformation"),
                P("mobilephone", "Mobile Phone Number", "string", "text", "contactinformation"),
                P("company", "Company Name", "string", "text", "contactinformation"),
                P("jobtitle", "Job Title", "string", "text", "contactinformation"),
                P("website", "Website URL", "string", "text", "contactinformation"),
                P("city", "City", "string", "text", "contactinformation"),
                P("state", "State/Region", "string", "text", "contactinformation"),
                P("country", "Country/Region", "string", "text", "contactinformation"),
                P("zip", "Postal Code", "string", "text", "contactinformation"),
                P("address", "Street Address", "string", "text", "contactinformation"),
                P("industry", "Industry", "string", "text", "contactinformation"),
                P("notes_last_contacted", "Last Contacted", "datetime", "date", "contactinformation"),
                P("hs_lead_status", "Lead Status", "enumeration", "select", "contactinformation", options: ["NEW", "OPEN", "IN_PROGRESS", "OPEN_DEAL", "UNQUALIFIED", "ATTEMPTED_TO_CONTACT", "CONNECTED", "BAD_TIMING"]),
                P("lifecyclestage", "Lifecycle Stage", "enumeration", "select", "contactinformation", options: ["subscriber", "lead", "marketingqualifiedlead", "salesqualifiedlead", "opportunity", "customer", "evangelist", "other"]),
                P("hs_email_optout", "Unsubscribed from all email", "bool", "booleancheckbox", "contactinformation"),
                P("num_associated_deals", "Associated Deals", "number", "number", "contactinformation"),
                P("total_revenue", "Total Revenue", "number", "number", "contactinformation"),
                P("tags", "Tags", "enumeration", "checkbox", "contactinformation", options: ["vip", "enterprise", "beta", "partner", "churn-risk", "newsletter"]),
            ]);

        // 0-2 Companies
        Register(registry, now, "0-2", "companies", "Company", "Companies", "companies", "name",
            ["domain", "industry", "city", "annualrevenue"],
            ["name", "domain", "industry", "city", "phone"],
            ["company", "companies", "0-2"],
            groups: [("companyinformation", "Company information")],
            props:
            [
                P("name", "Name", "string", "text", "companyinformation", "Company name"),
                P("domain", "Company Domain Name", "string", "text", "companyinformation"),
                P("industry", "Industry", "string", "text", "companyinformation"),
                P("phone", "Phone Number", "string", "text", "companyinformation"),
                P("city", "City", "string", "text", "companyinformation"),
                P("state", "State/Region", "string", "text", "companyinformation"),
                P("country", "Country/Region", "string", "text", "companyinformation"),
                P("zip", "Postal Code", "string", "text", "companyinformation"),
                P("address", "Street Address", "string", "text", "companyinformation"),
                P("website", "Website URL", "string", "text", "companyinformation"),
                P("description", "Description", "string", "textarea", "companyinformation"),
                P("numberofemployees", "Number of Employees", "number", "number", "companyinformation"),
                P("annualrevenue", "Annual Revenue", "number", "number", "companyinformation"),
                P("lifecyclestage", "Lifecycle Stage", "enumeration", "select", "companyinformation", options: ["subscriber", "lead", "marketingqualifiedlead", "salesqualifiedlead", "opportunity", "customer", "evangelist", "other"]),
                P("type", "Type", "enumeration", "select", "companyinformation", options: ["PROSPECT", "PARTNER", "RESELLER", "VENDOR", "OTHER"]),
                P("total_revenue", "Total Revenue", "number", "number", "companyinformation"),
                P("num_associated_contacts", "Associated Contacts", "number", "number", "companyinformation"),
                P("num_associated_deals", "Associated Deals", "number", "number", "companyinformation"),
            ]);

        // 0-3 Deals
        Register(registry, now, "0-3", "deals", "Deal", "Deals", "0-3", "dealname",
            ["amount", "dealstage", "pipeline", "closedate"],
            ["dealname", "description", "dealstage", "pipeline"],
            ["deal", "deals", "0-3"],
            supportsPipelines: true,
            pipelineProperty: "pipeline",
            stageProperty: "dealstage",
            groups: [("dealinformation", "Deal information")],
            props:
            [
                P("dealname", "Deal Name", "string", "text", "dealinformation", "Deal name"),
                P("amount", "Amount", "number", "number", "dealinformation", "Deal amount"),
                P("dealstage", "Deal Stage", "enumeration", "select", "dealinformation", options: ["appointmentscheduled", "qualifiedtobuy", "presentationscheduled", "decisionmakerboughtin", "contractsent", "closedwon", "closedlost"]),
                P("pipeline", "Pipeline", "enumeration", "select", "dealinformation", options: ["default"]),
                P("closedate", "Close Date", "datetime", "date", "dealinformation"),
                P("dealtype", "Deal Type", "enumeration", "select", "dealinformation", options: ["newbusiness", "existingbusiness"]),
                P("description", "Deal Description", "string", "textarea", "dealinformation"),
                P("hs_priority", "Priority", "enumeration", "select", "dealinformation", options: ["low", "medium", "high"]),
                P("deal_currency_code", "Currency", "string", "text", "dealinformation"),
                P("hs_is_closed", "Is Closed", "bool", "booleancheckbox", "dealinformation"),
                P("hs_is_closed_won", "Is Closed Won", "bool", "booleancheckbox", "dealinformation"),
                P("hs_deal_stage_probability", "Deal Probability", "number", "number", "dealinformation"),
            ]);

        // 0-5 Tickets
        Register(registry, now, "0-5", "tickets", "Ticket", "Tickets", "tickets", "subject",
            ["hs_pipeline_stage", "hs_ticket_priority", "hs_pipeline"],
            ["subject", "content"],
            ["ticket", "tickets", "0-5"],
            supportsPipelines: true,
            pipelineProperty: "hs_pipeline",
            stageProperty: "hs_pipeline_stage",
            groups: [("ticketinformation", "Ticket information")],
            props:
            [
                P("subject", "Ticket Name", "string", "text", "ticketinformation"),
                P("content", "Ticket Description", "string", "textarea", "ticketinformation"),
                P("hs_pipeline", "Pipeline", "enumeration", "select", "ticketinformation", options: ["0"]),
                P("hs_pipeline_stage", "Ticket Status", "enumeration", "select", "ticketinformation", options: ["1", "2", "3", "4"]),
                P("hs_ticket_priority", "Priority", "enumeration", "select", "ticketinformation", options: ["LOW", "MEDIUM", "HIGH", "URGENT"]),
                P("hs_ticket_category", "Category", "string", "text", "ticketinformation"),
                P("source_type", "Source", "string", "text", "ticketinformation"),
            ]);

        // 0-7 Products
        Register(registry, now, "0-7", "products", "Product", "Products", "products", "name",
            ["hs_sku", "price"],
            ["name", "description", "hs_sku"],
            ["product", "products", "0-7"],
            groups: [("productinformation", "Product information")],
            props:
            [
                P("name", "Name", "string", "text", "productinformation"),
                P("description", "Description", "string", "textarea", "productinformation"),
                P("price", "Unit Price", "number", "number", "productinformation"),
                P("hs_sku", "SKU", "string", "text", "productinformation"),
                P("hs_cost_of_goods_sold", "Unit Cost", "number", "number", "productinformation"),
                P("hs_recurring_billing_period", "Billing Period", "string", "text", "productinformation"),
                P("recurringbillingfrequency", "Billing Frequency", "string", "text", "productinformation"),
            ]);

        // 0-8 Line Items
        Register(registry, now, "0-8", "line_items", "Line Item", "Line Items", "line_items", "name",
            ["quantity", "price", "amount"],
            ["name", "description", "hs_sku"],
            ["line_item", "line_items", "line-items", "0-8"],
            groups: [("lineiteminformation", "Line item information")],
            props:
            [
                P("name", "Name", "string", "text", "lineiteminformation"),
                P("description", "Description", "string", "textarea", "lineiteminformation"),
                P("quantity", "Quantity", "number", "number", "lineiteminformation"),
                P("price", "Unit Price", "number", "number", "lineiteminformation"),
                P("amount", "Net Price", "number", "number", "lineiteminformation"),
                P("discount", "Discount", "number", "number", "lineiteminformation"),
                P("hs_sku", "SKU", "string", "text", "lineiteminformation"),
                P("hs_product_id", "Product ID", "string", "text", "lineiteminformation"),
            ]);

        // 0-14 Quotes
        Register(registry, now, "0-14", "quotes", "Quote", "Quotes", "quotes", "hs_title",
            ["hs_status", "hs_expiration_date"],
            ["hs_title", "hs_comments"],
            ["quote", "quotes", "0-14"],
            groups: [("quoteinformation", "Quote information")],
            props:
            [
                P("hs_title", "Title", "string", "text", "quoteinformation"),
                P("hs_expiration_date", "Expiration Date", "datetime", "date", "quoteinformation"),
                P("hs_status", "Status", "string", "text", "quoteinformation"),
                P("hs_comments", "Comments", "string", "textarea", "quoteinformation"),
                P("hs_terms", "Terms", "string", "textarea", "quoteinformation"),
                P("hs_quote_amount", "Quote Amount", "number", "number", "quoteinformation"),
                P("hs_currency", "Currency", "string", "text", "quoteinformation"),
            ]);

        // Engagements
        Register(registry, now, "0-48", "calls", "Call", "Calls", "calls", "hs_call_title",
            ["hs_call_status", "hs_call_duration", "hs_timestamp"],
            ["hs_call_title", "hs_call_body"],
            ["call", "calls", "0-48"],
            groups: [("callinformation", "Call information")],
            props:
            [
                P("hs_call_title", "Call Title", "string", "text", "callinformation"),
                P("hs_call_body", "Call Notes", "string", "textarea", "callinformation"),
                P("hs_call_duration", "Duration (ms)", "number", "number", "callinformation"),
                P("hs_call_status", "Call Status", "string", "text", "callinformation"),
                P("hs_call_direction", "Direction", "string", "text", "callinformation"),
                P("hs_call_disposition", "Call Outcome", "string", "text", "callinformation"),
                P("hs_call_to_number", "To Number", "string", "text", "callinformation"),
                P("hs_call_from_number", "From Number", "string", "text", "callinformation"),
                P("hs_timestamp", "Activity Date", "datetime", "date", "callinformation"),
            ]);

        Register(registry, now, "0-49", "emails", "Email", "Emails", "emails", "hs_email_subject",
            ["hs_email_status", "hs_timestamp"],
            ["hs_email_subject", "hs_email_text"],
            ["email", "emails", "0-49"],
            groups: [("emailinformation", "Email information")],
            props:
            [
                P("hs_email_subject", "Subject", "string", "text", "emailinformation"),
                P("hs_email_text", "Body Text", "string", "textarea", "emailinformation"),
                P("hs_email_html", "Body HTML", "string", "textarea", "emailinformation"),
                P("hs_email_status", "Status", "string", "text", "emailinformation"),
                P("hs_email_direction", "Direction", "string", "text", "emailinformation"),
                P("hs_email_headers", "Headers", "string", "textarea", "emailinformation"),
                P("hs_timestamp", "Activity Date", "datetime", "date", "emailinformation"),
            ]);

        Register(registry, now, "0-47", "meetings", "Meeting", "Meetings", "meetings", "hs_meeting_title",
            ["hs_meeting_outcome", "hs_timestamp"],
            ["hs_meeting_title", "hs_meeting_body"],
            ["meeting", "meetings", "0-47"],
            groups: [("meetinginformation", "Meeting information")],
            props:
            [
                P("hs_meeting_title", "Title", "string", "text", "meetinginformation"),
                P("hs_meeting_body", "Description", "string", "textarea", "meetinginformation"),
                P("hs_meeting_location", "Location", "string", "text", "meetinginformation"),
                P("hs_meeting_start_time", "Start Time", "datetime", "date", "meetinginformation"),
                P("hs_meeting_end_time", "End Time", "datetime", "date", "meetinginformation"),
                P("hs_meeting_outcome", "Outcome", "string", "text", "meetinginformation"),
                P("hs_timestamp", "Activity Date", "datetime", "date", "meetinginformation"),
            ]);

        Register(registry, now, "0-46", "notes", "Note", "Notes", "notes", "hs_note_body",
            ["hs_timestamp"],
            ["hs_note_body"],
            ["note", "notes", "0-46"],
            groups: [("noteinformation", "Note information")],
            props:
            [
                P("hs_note_body", "Note Body", "string", "textarea", "noteinformation"),
                P("hs_timestamp", "Activity Date", "datetime", "date", "noteinformation"),
            ]);

        Register(registry, now, "0-27", "tasks", "Task", "Tasks", "tasks", "hs_task_subject",
            ["hs_task_status", "hs_task_priority", "hs_timestamp"],
            ["hs_task_subject", "hs_task_body"],
            ["task", "tasks", "0-27"],
            groups: [("taskinformation", "Task information")],
            props:
            [
                P("hs_task_subject", "Task Title", "string", "text", "taskinformation"),
                P("hs_task_body", "Notes", "string", "textarea", "taskinformation"),
                P("hs_task_status", "Status", "string", "text", "taskinformation"),
                P("hs_task_priority", "Priority", "string", "text", "taskinformation"),
                P("hs_task_type", "Type", "string", "text", "taskinformation"),
                P("hs_timestamp", "Due Date", "datetime", "date", "taskinformation"),
            ]);

        Register(registry, now, "0-18", "communications", "Communication", "Communications", "communications", "hs_communication_body",
            ["hs_communication_channel_type", "hs_timestamp"],
            ["hs_communication_body"],
            ["communication", "communications", "0-18"],
            groups: [("communicationinformation", "Communication information")],
            props:
            [
                P("hs_communication_body", "Body", "string", "textarea", "communicationinformation"),
                P("hs_communication_channel_type", "Channel Type", "string", "text", "communicationinformation"),
                P("hs_communication_logged_from", "Logged From", "string", "text", "communicationinformation"),
                P("hs_timestamp", "Activity Date", "datetime", "date", "communicationinformation"),
            ]);

        Register(registry, now, "0-116", "postal_mail", "Postal Mail", "Postal Mail", "postal_mail", "hs_mail_body",
            ["hs_timestamp"],
            ["hs_mail_body"],
            ["postal_mail", "0-116"],
            groups: [("postalmailinformation", "Postal mail information")],
            props:
            [
                P("hs_mail_body", "Body", "string", "textarea", "postalmailinformation"),
                P("hs_timestamp", "Activity Date", "datetime", "date", "postalmailinformation"),
            ]);

        Register(registry, now, "0-19", "feedback_submissions", "Feedback Submission", "Feedback Submissions", "feedback_submissions", "hs_submission_name",
            ["name", "hs_response_group"],
            ["hs_submission_name", "name"],
            ["feedback_submission", "feedback_submissions", "0-19"],
            groups: [("feedbackinformation", "Feedback information")],
            props:
            [
                P("hs_submission_name", "Submission Name", "string", "text", "feedbackinformation"),
                P("name", "Name", "string", "text", "feedbackinformation"),
                P("hs_response_group", "Response Group", "string", "text", "feedbackinformation"),
                P("hs_sentiment", "Sentiment", "string", "text", "feedbackinformation"),
                P("hs_value", "Score", "number", "number", "feedbackinformation"),
                P("hs_content", "Comment", "string", "textarea", "feedbackinformation"),
            ]);

        // Additional Standard Objects
        RegisterSimpleObject(registry, now, "0-421", "appointments", "Appointment", "Appointments", "hs_appointment_name",
            ["appointment", "appointments", "0-421"],
            [P("hs_appointment_name", "Appointment Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_appointment_start", "Start Time", "datetime", "date"), P("hs_appointment_end", "End Time", "datetime", "date")]);

        RegisterSimpleObject(registry, now, "0-136", "leads", "Lead", "Leads", "hs_lead_name",
            ["lead", "leads", "0-136"],
            [P("hs_lead_name", "Lead Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_lead_type", "Lead Type", "string", "text"), P("hs_lead_label", "Lead Label", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-115", "users", "User", "Users", "hs_email",
            ["user", "users", "0-115"],
            [P("hs_email", "Email", "string", "text"), P("hs_given_name", "First Name", "string", "text"), P("hs_family_name", "Last Name", "string", "text"), P("name", "Name", "string", "text")]);

        // Commerce Objects
        RegisterSimpleObject(registry, now, "0-132", "carts", "Cart", "Carts", "name",
            ["cart", "carts", "0-132"],
            [P("name", "Name", "string", "text"), P("hs_cart_status", "Cart Status", "string", "text"), P("hs_cart_total", "Cart Total", "number", "number"), P("hs_currency_code", "Currency Code", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-123", "orders", "Order", "Orders", "hs_order_name",
            ["order", "orders", "0-123"],
            [P("hs_order_name", "Order Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_order_status", "Order Status", "string", "text"), P("hs_order_total", "Order Total", "number", "number"), P("hs_total_price", "Total Price", "number", "number"), P("hs_currency_code", "Currency Code", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-53", "invoices", "Invoice", "Invoices", "hs_invoice_number",
            ["invoice", "invoices", "0-53"],
            [P("hs_invoice_number", "Invoice Number", "string", "text"), P("name", "Name", "string", "text"), P("hs_invoice_status", "Invoice Status", "string", "text"), P("hs_total_amount", "Total Amount", "number", "number"), P("hs_amount_billed", "Amount Billed", "number", "number"), P("hs_due_date", "Due Date", "datetime", "date"), P("hs_currency", "Currency", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-129", "discounts", "Discount", "Discounts", "hs_discount_name",
            ["discount", "discounts", "0-129"],
            [P("hs_discount_name", "Discount Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_discount_code", "Discount Code", "string", "text"), P("hs_discount_percentage", "Discount Percentage", "number", "number"), P("hs_value", "Value", "number", "number")]);

        RegisterSimpleObject(registry, now, "0-130", "fees", "Fee", "Fees", "hs_fee_name",
            ["fee", "fees", "0-130"],
            [P("hs_fee_name", "Fee Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_fee_amount", "Fee Amount", "number", "number"), P("hs_fee_type", "Fee Type", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-131", "taxes", "Tax", "Taxes", "hs_tax_name",
            ["tax", "taxes", "0-131"],
            [P("hs_tax_name", "Tax Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_tax_amount", "Tax Amount", "number", "number"), P("hs_tax_rate", "Tax Rate", "number", "number")]);

        RegisterSimpleObject(registry, now, "0-101", "commerce_payments", "Payment", "Payments", "name",
            ["commerce_payment", "commerce_payments", "payment", "payments", "0-101"],
            [P("name", "Name", "string", "text"), P("hs_payment_amount", "Payment Amount", "number", "number"), P("hs_initial_amount", "Initial Amount", "number", "number"), P("hs_currency_code", "Currency", "string", "text"), P("hs_latest_status", "Status", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-69", "commerce_subscriptions", "Subscription", "Subscriptions", "hs_subscription_name",
            ["commerce_subscription", "commerce_subscriptions", "subscription", "subscriptions", "0-69"],
            [P("hs_subscription_name", "Subscription Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_status", "Status", "string", "text"), P("hs_recurring_billing_amount", "Billing Amount", "number", "number")]);

        // Specialized Objects
        RegisterSimpleObject(registry, now, "0-420", "listings", "Listing", "Listings", "hs_listing_name",
            ["listing", "listings", "0-420"],
            [P("hs_listing_name", "Listing Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_price", "Price", "number", "number")]);

        RegisterSimpleObject(registry, now, "0-163", "contracts", "Contract", "Contracts", "hs_contract_name",
            ["contract", "contracts", "0-163"],
            [P("hs_contract_name", "Contract Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_contract_status", "Status", "string", "text"), P("hs_contract_value", "Contract Value", "number", "number")]);

        RegisterSimpleObject(registry, now, "0-410", "courses", "Course", "Courses", "hs_course_name",
            ["course", "courses", "0-410"],
            [P("hs_course_name", "Course Name", "string", "text"), P("name", "Name", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-162", "services", "Service", "Services", "name",
            ["service", "services", "0-162"],
            [P("name", "Name", "string", "text"), P("hs_service_name", "Service Name", "string", "text"), P("hs_status", "Status", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-127", "deal_splits", "Deal Split", "Deal Splits", "hs_split_percentage",
            ["deal_split", "deal_splits", "0-127"],
            [P("hs_split_percentage", "Split Percentage", "number", "number"), P("hs_deal_split_owner", "Owner", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-50", "goal_targets", "Goal", "Goals", "hs_goal_name",
            ["goal", "goals", "goal_target", "goal_targets", "0-50"],
            [P("hs_goal_name", "Goal Name", "string", "text"), P("name", "Name", "string", "text"), P("hs_target_amount", "Target Amount", "number", "number")]);

        RegisterSimpleObject(registry, now, "0-164", "partner_clients", "Partner Client", "Partner Clients", "hs_partner_name",
            ["partner_client", "partner_clients", "0-164"],
            [P("hs_partner_name", "Partner Name", "string", "text"), P("name", "Name", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-165", "partner_services", "Partner Service", "Partner Services", "hs_service_name",
            ["partner_service", "partner_services", "0-165"],
            [P("hs_service_name", "Service Name", "string", "text"), P("name", "Name", "string", "text")]);

        RegisterSimpleObject(registry, now, "0-166", "transcriptions", "Transcription", "Transcriptions", "name",
            ["transcription", "transcriptions", "0-166"],
            [P("name", "Name", "string", "text"), P("hs_transcription_text", "Transcription Text", "string", "textarea")]);

        // Seed Default Pipelines
        registry.SeedPipeline(new PipelineMetadata
        {
            Id = "default",
            ObjectTypeId = "0-3",
            Label = "Sales Pipeline",
            DisplayOrder = 0,
            CreatedAt = now,
            UpdatedAt = now,
            Stages =
            [
                Stage("appointmentscheduled", "default", "Appointment Scheduled", 0, new() { ["probability"] = "0.2" }, now),
                Stage("qualifiedtobuy", "default", "Qualified to Buy", 1, new() { ["probability"] = "0.4" }, now),
                Stage("presentationscheduled", "default", "Presentation Scheduled", 2, new() { ["probability"] = "0.6" }, now),
                Stage("decisionmakerboughtin", "default", "Decision Maker Bought-In", 3, new() { ["probability"] = "0.8" }, now),
                Stage("contractsent", "default", "Contract Sent", 4, new() { ["probability"] = "0.9" }, now),
                Stage("closedwon", "default", "Closed Won", 5, new() { ["isClosed"] = "true", ["probability"] = "1.0" }, now),
                Stage("closedlost", "default", "Closed Lost", 6, new() { ["isClosed"] = "true", ["probability"] = "0.0" }, now)
            ]
        });

        registry.SeedPipeline(new PipelineMetadata
        {
            Id = "0",
            ObjectTypeId = "0-5",
            Label = "Support Pipeline",
            DisplayOrder = 0,
            CreatedAt = now,
            UpdatedAt = now,
            Stages =
            [
                Stage("1", "0", "New", 0, new() { ["ticketState"] = "OPEN" }, now),
                Stage("2", "0", "Waiting on contact", 1, new() { ["ticketState"] = "OPEN" }, now),
                Stage("3", "0", "Waiting on us", 2, new() { ["ticketState"] = "OPEN" }, now),
                Stage("4", "0", "Closed", 3, new() { ["isClosed"] = "true", ["ticketState"] = "CLOSED" }, now)
            ]
        });
    }

    private static void RegisterSimpleObject(
        ObjectTypeRegistry registry,
        DateTimeOffset now,
        string objectTypeId,
        string name,
        string singular,
        string plural,
        string primaryDisplay,
        string[] aliases,
        PropertySpec[] props) =>
        Register(
            registry,
            now,
            objectTypeId,
            name,
            singular,
            plural,
            name,
            primaryDisplay,
            [],
            [primaryDisplay],
            aliases,
            groups: [("default", $"{singular} information")],
            props: props);

    private static void Register(
        ObjectTypeRegistry registry,
        DateTimeOffset now,
        string objectTypeId,
        string name,
        string singular,
        string plural,
        string routeSegment,
        string primaryDisplay,
        string[] secondaryDisplay,
        string[] searchable,
        string[] aliases,
        bool supportsPipelines = false,
        string? pipelineProperty = null,
        string? stageProperty = null,
        (string Name, string Label)[]? groups = null,
        PropertySpec[]? props = null)
    {
        var def = new ObjectTypeDefinition
        {
            ObjectTypeId = objectTypeId,
            Name = name,
            SingularLabel = singular,
            PluralLabel = plural,
            RouteSegment = routeSegment,
            IsCustom = false,
            PrimaryDisplayProperty = primaryDisplay,
            SecondaryDisplayProperties = [.. secondaryDisplay],
            SearchableProperties = [.. searchable],
            Aliases = [.. aliases],
            SupportsPipelines = supportsPipelines,
            PipelinePropertyName = pipelineProperty,
            StagePropertyName = stageProperty,
            CreatedAt = now,
            UpdatedAt = now
        };

        registry.SeedObjectType(def);

        if (groups != null)
        {
            for (var i = 0; i < groups.Length; i++)
            {
                registry.SeedPropertyGroup(new PropertyGroupMetadata
                {
                    ObjectTypeId = objectTypeId,
                    Name = groups[i].Name,
                    Label = groups[i].Label,
                    DisplayOrder = i,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
        }

        // Seed standard system properties on every CRM object
        SeedSystemProperties(registry, objectTypeId, now);

        if (props != null)
        {
            var order = 10;
            foreach (var p in props)
            {
                registry.SeedProperty(new PropertyMetadata
                {
                    ObjectTypeId = objectTypeId,
                    Name = p.Name,
                    Label = p.Label,
                    Type = p.Type,
                    FieldType = p.FieldType,
                    GroupName = p.GroupName ?? (groups is { Length: > 0 } ? groups[0].Name : "default"),
                    Description = p.Description,
                    HasUniqueValue = p.HasUniqueValue,
                    Options = p.Options?.Select((opt, idx) => new PropertyOptionMetadata
                    {
                        Value = opt,
                        Label = opt,
                        DisplayOrder = idx
                    }).ToList() ?? [],
                    DisplayOrder = order++,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
        }
    }

    internal static IReadOnlySet<string> SystemPropertyNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "hs_object_id",
        "createdate",
        "hs_lastmodifieddate",
        "lastmodifieddate",
        "hs_merged_object_ids",
        "hubspot_owner_id"
    };

    internal static void SeedSystemProperties(ObjectTypeRegistry registry, string objectTypeId, DateTimeOffset now)
    {
        registry.SeedProperty(new PropertyMetadata
        {
            ObjectTypeId = objectTypeId,
            Name = "hs_object_id",
            Label = "Record ID",
            Type = "number",
            FieldType = "number",
            GroupName = "system",
            ReadOnlyValue = true,
            ReadOnlyDefinition = true,
            DisplayOrder = 0,
            CreatedAt = now,
            UpdatedAt = now
        });
        registry.SeedProperty(new PropertyMetadata
        {
            ObjectTypeId = objectTypeId,
            Name = "createdate",
            Label = "Create Date",
            Type = "datetime",
            FieldType = "date",
            GroupName = "system",
            ReadOnlyValue = true,
            ReadOnlyDefinition = true,
            DisplayOrder = 1,
            CreatedAt = now,
            UpdatedAt = now
        });
        registry.SeedProperty(new PropertyMetadata
        {
            ObjectTypeId = objectTypeId,
            Name = "hs_lastmodifieddate",
            Label = "Last Modified Date",
            Type = "datetime",
            FieldType = "date",
            GroupName = "system",
            ReadOnlyValue = true,
            ReadOnlyDefinition = true,
            DisplayOrder = 2,
            CreatedAt = now,
            UpdatedAt = now
        });
        registry.SeedProperty(new PropertyMetadata
        {
            ObjectTypeId = objectTypeId,
            Name = "lastmodifieddate",
            Label = "Last Modified Date",
            Type = "datetime",
            FieldType = "date",
            GroupName = "system",
            ReadOnlyValue = true,
            ReadOnlyDefinition = true,
            DisplayOrder = 3,
            CreatedAt = now,
            UpdatedAt = now
        });
        registry.SeedProperty(new PropertyMetadata
        {
            ObjectTypeId = objectTypeId,
            Name = "hs_merged_object_ids",
            Label = "Merged Record IDs",
            Type = "string",
            FieldType = "text",
            GroupName = "system",
            ReadOnlyValue = true,
            ReadOnlyDefinition = true,
            DisplayOrder = 4,
            CreatedAt = now,
            UpdatedAt = now
        });
        registry.SeedProperty(new PropertyMetadata
        {
            ObjectTypeId = objectTypeId,
            Name = "hubspot_owner_id",
            Label = "Owner",
            Type = "enumeration",
            FieldType = "select",
            GroupName = "system",
            DisplayOrder = 5,
            CreatedAt = now,
            UpdatedAt = now
        });
    }

    private static PipelineStageMetadata Stage(
        string id,
        string pipelineId,
        string label,
        int order,
        Dictionary<string, string>? metadata,
        DateTimeOffset now) => new()
        {
            Id = id,
            PipelineId = pipelineId,
            Label = label,
            DisplayOrder = order,
            Metadata = metadata ?? new(StringComparer.OrdinalIgnoreCase),
            CreatedAt = now,
            UpdatedAt = now
        };

    private static PropertySpec P(
        string name,
        string label,
        string type,
        string fieldType,
        string? groupName = null,
        string? description = null,
        string[]? options = null,
        bool hasUniqueValue = false) =>
        new(name, label, type, fieldType, groupName, description, options, hasUniqueValue);

    private sealed record PropertySpec(
        string Name,
        string Label,
        string Type,
        string FieldType,
        string? GroupName,
        string? Description,
        string[]? Options,
        bool HasUniqueValue = false);
}
