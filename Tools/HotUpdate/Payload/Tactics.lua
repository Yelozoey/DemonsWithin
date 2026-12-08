return function(goal, observation)
    if goal == "pursue" and observation.retreat_seconds >= 0.4 and observation.retreat_speed >= 0.35 then
        return 70
    end
    if goal == "contain_pressure" and observation.attacks >= 2 then
        return 60
    end
    if goal == "flank" and observation.dodges >= 2 then
        return 30
    end
    return 0
end
